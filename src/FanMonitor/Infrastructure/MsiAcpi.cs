using System.Management;
using FanMonitor.Domain;

namespace FanMonitor.Infrastructure;

/// <summary>
/// Spricht über die WMI-Klasse „MSI_ACPI“ (Namensraum root\wmi) mit dem Embedded Controller (EC) des MSI-Laptops –
/// derselbe Weg, den auch MSI Center benutzt. Damit lassen sich die Lüfterdrehzahlen lesen und der Cooler-Boost-Modus
/// (alle Lüfter auf Höchstdrehzahl) ein- und ausschalten.
/// <para>
/// Aufbau der Aufrufe (aus der Arbeitsweise von MSI Center abgeleitet): Jede WMI-Methode bekommt ein Datenpaket
/// („Package_32“, 32 Byte). Byte 0 ist der Befehl, bei Schreibbefehlen folgen ab Byte 1 die Daten. Die Antwort ist
/// ebenfalls ein Paket: Byte 0 ist ein Statuswert (größer 0 = erfolgreich), ab Byte 1 stehen die Daten.
/// </para>
/// <para>
/// Der Zugriff funktioniert nur mit Administratorrechten und nur auf Geräten mit MSI-WMI-Version 2 oder höher.
/// Alle Methoden sind thread-sicher (ein Aufruf nach dem anderen).
/// </para>
/// </summary>
public sealed class MsiAcpi
{
    /// <summary>WMI-Namensraum der MSI-Schnittstelle.</summary>
    private const string Scope = @"root\wmi";

    /// <summary>Größe eines Datenpakets in Byte (Klasse „Package_32“).</summary>
    private const int PackageSize = 32;

    /// <summary>Befehl für „Get_Thermal“, der das EC-Register mit dem Cooler-Boost-Bit liefert.</summary>
    private const byte ThermalCoolerBoostCommand = 3;

    /// <summary>Adresse des EC-Registers, in dem Bit 7 den Cooler Boost schaltet.</summary>
    private const byte EcCoolerBoostRegister = 0x98;

    /// <summary>Das Bit im Register, das Cooler Boost bedeutet (Bit 7).</summary>
    private const byte CoolerBoostBit = 0x80;

    /// <summary>Erste Adresse der Lüfterkennlinie des Prozessorlüfters (7 Stufen: 0x72 bis 0x78, Werte in Prozent).</summary>
    private const byte CpuTableStart = 0x72;

    /// <summary>Erste Adresse der Lüfterkennlinie des Grafiklüfters (7 Stufen: 0x8A bis 0x90, Werte in Prozent).</summary>
    private const byte GpuTableStart = 0x8A;

    /// <summary>Register des Lüftermodus; Bit 7 schaltet von der Werkseinstellung auf die eigene Kennlinie.</summary>
    private const byte FanModeRegister = 0xD4;

    /// <summary>Das Bit im Lüftermodus-Register, das die eigene Kennlinie aktiviert (Bit 7).</summary>
    private const byte CustomCurveBit = 0x80;

    /// <summary>Kleinste unterstützte WMI-Hauptversion.</summary>
    private const int MinimumWmiMajor = 2;

    /// <summary>Verhindert, dass zwei Aufrufe gleichzeitig mit dem Controller sprechen.</summary>
    private readonly object _lock = new();

    /// <summary>Firmware-Angabe des Controllers; wird beim ersten Lesen einmal geholt.</summary>
    private string? _firmware;

    /// <summary>Die WMI-Instanz der MSI-Schnittstelle; null, solange nicht geöffnet.</summary>
    private ManagementObject? _instance;

    /// <summary>Firmware-Angabe des Controllers (erst nach dem ersten <see cref="Read"/> bekannt, sonst leer).</summary>
    public string Firmware => _firmware ?? "";

    /// <summary>Wahr, wenn <see cref="TryOpen"/> erfolgreich war.</summary>
    public bool IsOpen => _instance is not null;

    /// <summary>Fehlertext, falls die Schnittstelle nicht geöffnet werden konnte; sonst leer.</summary>
    public string Error { get; private set; } = "";

    // ---- Reine Rechenfunktionen (ohne Hardwarezugriff, einzeln testbar) ------------------------------

    /// <summary>
    /// Rechnet den Rohwert des Lüfterzählers in Umdrehungen pro Minute um. Der Controller liefert die Zeit
    /// einer Umdrehung in Zähltakten von 62,5 µs (zwei Impulse je Umdrehung); 0 bedeutet: Lüfter steht.
    /// </summary>
    /// <param name="high">Oberes Byte des Rohwerts.</param>
    /// <param name="low">Unteres Byte des Rohwerts.</param>
    /// <returns>Drehzahl in U/min (0 = Lüfter steht).</returns>
    public static int RpmFromRaw(byte high, byte low)
    {
        var raw = (high << 8) + low;
        return raw == 0 ? 0 : (int)(60_000_000.0 / (raw * 2 * 62.5));
    }

    /// <summary>Setzt oder löscht das Cooler-Boost-Bit (Bit 7) in einem Registerwert; alle anderen Bits bleiben unverändert.</summary>
    /// <param name="register">Aktueller Wert des EC-Registers 0x98.</param>
    /// <param name="enabled">Wahr = Cooler Boost ein, falsch = aus.</param>
    public static byte WithCoolerBoost(byte register, bool enabled) =>
        enabled ? (byte)(register | CoolerBoostBit) : (byte)(register & ~CoolerBoostBit);

    /// <summary>Liest eine 16-Bit-Zahl (niederwertiges Byte zuerst) aus einem Antwortpaket.</summary>
    private static int Word(byte[] packet, int index) => packet[index] | (packet[index + 1] << 8);

    /// <summary>
    /// Wertet die drei Antwortpakete von <c>Get_MasterBattery</c> (Befehle 1, 2 und 3) aus. Das Zuordnung wurde durch
    /// Vergleich mit den Windows-Werten ermittelt (Spannung und Kapazitäten stimmen auf 0,2 % überein):
    /// Befehl 1 = Entwurfskapazität (Byte 1–2) und Nennspannung (3–4); Befehl 2 = Vollkapazität (5–6);
    /// Befehl 3 = Restladung (1–2) und aktuelle Spannung (3–4). Byte 0 ist jeweils der Status.
    /// </summary>
    /// <param name="info1">Antwort auf Befehl 1.</param>
    /// <param name="info2">Antwort auf Befehl 2.</param>
    /// <param name="info3">Antwort auf Befehl 3.</param>
    /// <returns>Die Akkudaten, oder null, wenn ein Paket einen Fehler meldet oder die Werte unsinnig sind.</returns>
    public static EcBattery? ParseBattery(byte[] info1, byte[] info2, byte[] info3)
    {
        if (info1.Length < 7 || info2.Length < 7 || info3.Length < 5 || info1[0] == 0 || info2[0] == 0 || info3[0] == 0)
        {
            return null;
        }
        var battery = new EcBattery(Word(info1, 1), Word(info2, 5), Word(info3, 1), Word(info1, 3), Word(info3, 3));
        return battery.DesignMah > 0 && battery.FullMah > 0 && battery.Millivolts is > 3000 and < 40000 ? battery : null;
    }

    /// <summary>
    /// Wandelt die Antwort von <c>Get_EC</c> in die Firmware-Angabe um: Die Bytes 2 bis 29 enthalten Version und
    /// Build-Datum als zusammenhängender Text („1824EMS1.1080627202514:28:38“ = Version „1824EMS1.108“, Datum 06.27.2025
    /// im Format MMTTJJJJ, Uhrzeit 14:28:38). Er wird lesbar aufbereitet („1824EMS1.108 (27.06.2025 14:28:38)“); passt der Text
    /// nicht zu diesem Muster, bleibt er unverändert (ohne Steuerzeichen und Leerraum am Rand).
    /// </summary>
    /// <param name="packet">Antwortpaket von Get_EC.</param>
    public static string ParseFirmware(byte[] packet)
    {
        if (packet.Length < 30 || packet[0] == 0)
        {
            return "";
        }
        var text = new string(System.Text.Encoding.ASCII.GetString(packet, 2, 28).Where(c => !char.IsControl(c)).ToArray()).Trim();
        var match = System.Text.RegularExpressions.Regex.Match(text, @"^(\S+?\.\d{3})(\d{2})(\d{2})(\d{4})(\d{2}:\d{2}:\d{2})$");
        return match.Success
            ? $"{match.Groups[1].Value} ({match.Groups[3].Value}.{match.Groups[2].Value}.{match.Groups[4].Value} {match.Groups[5].Value})"
            : text;
    }

    /// <summary>Wahr, wenn im Registerwert das Cooler-Boost-Bit (Bit 7) gesetzt ist.</summary>
    /// <param name="register">Wert des EC-Registers 0x98.</param>
    public static bool IsCoolerBoost(byte register) => (register & CoolerBoostBit) != 0;

    // ---- Öffnen --------------------------------------------------------------------------------

    /// <summary>
    /// Sucht die MSI-Schnittstelle und prüft die WMI-Version. Schlägt fehl ohne Administratorrechte, auf Geräten
    /// ohne MSI-Schnittstelle oder bei zu alter Version; <see cref="Error"/> nennt dann den Grund.
    /// </summary>
    /// <returns>Wahr, wenn die Schnittstelle benutzbar ist.</returns>
    public bool TryOpen()
    {
        lock (_lock)
        {
            _instance?.Dispose();
            _instance = null;
            try
            {
                using var cls = new ManagementClass(Scope, "MSI_ACPI", null);
                ManagementObject? chosen = null;
                foreach (ManagementObject candidate in cls.GetInstances())
                {
                    // Es gibt genau eine Instanz; die erste genügt.
                    chosen ??= candidate;
                    if (!ReferenceEquals(chosen, candidate))
                    {
                        candidate.Dispose();
                    }
                }
                if (chosen is null)
                {
                    Error = "Keine MSI-Schnittstelle (MSI_ACPI) gefunden – ist das ein MSI-Gerät mit installiertem MSI Center?";
                    return false;
                }

                // Version prüfen: Get_WMI liefert in Byte 1/2 die Haupt- und Nebenversion.
                _instance = chosen;
                var version = Invoke("Get_WMI", null, Array.Empty<byte>());
                if (version[1] < MinimumWmiMajor)
                {
                    Error = $"MSI-WMI-Version {version[1]}.{version[2]} wird nicht unterstützt (nötig: ab {MinimumWmiMajor}.0).";
                    _instance.Dispose();
                    _instance = null;
                    return false;
                }

                Error = "";
                return true;
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
            {
                Error = "Zugriff verweigert – für die Lüfter sind Administratorrechte nötig.";
            }
            catch (Exception ex)
            {
                Error = $"MSI-Schnittstelle nicht benutzbar: {ex.Message}";
            }
            _instance?.Dispose();
            _instance = null;
            return false;
        }
    }

    // ---- Lesen ---------------------------------------------------------------------------------

    /// <summary>
    /// Liest beide Lüfterdrehzahlen, die Prozessor- und Grafiktemperatur und den Cooler-Boost-Zustand. Fehler führen zu einem Zustand mit
    /// <see cref="FanState.Available"/> = falsch und einer Erklärung; es wird nichts geworfen.
    /// </summary>
    public FanState Read()
    {
        lock (_lock)
        {
            if (_instance is null)
            {
                return new FanState(false, null, null, null, Error);
            }
            try
            {
                int? cpu = null, gpu = null;
                var fan = Invoke("Get_Fan", 0, Array.Empty<byte>());
                if (fan[0] > 0)
                {
                    // Antwortbytes 1/2 = Prozessorlüfter, 3/4 = Grafiklüfter (je oberes und unteres Byte).
                    cpu = RpmFromRaw(fan[1], fan[2]);
                    gpu = RpmFromRaw(fan[3], fan[4]);
                }

                // Temperaturen: Get_Temperature, Befehl 0 → Antwortbyte 1 = Prozessor, Byte 2 = Grafik (in °C).
                int? cpuTemp = null, gpuTemp = null;
                var temperature = Invoke("Get_Temperature", 0, Array.Empty<byte>());
                if (temperature[0] > 0)
                {
                    cpuTemp = temperature[1];
                    gpuTemp = temperature[2];
                }

                // Akku: drei Abfragen (Entwurfs-/Vollkapazität, Restladung/Spannung); die Firmware ändert sich nie.
                var battery = ParseBattery(
                    Invoke("Get_MasterBattery", 1, Array.Empty<byte>()),
                    Invoke("Get_MasterBattery", 2, Array.Empty<byte>()),
                    Invoke("Get_MasterBattery", 3, Array.Empty<byte>()));
                _firmware ??= ParseFirmware(Invoke("Get_EC", null, Array.Empty<byte>()));
                return new FanState(true, cpu, gpu, ReadCoolerBoostLocked(), "", cpuTemp, gpuTemp, battery, _firmware);
            }
            catch (Exception ex)
            {
                return new FanState(false, null, null, null, $"Lüfter nicht lesbar: {ex.Message}");
            }
        }
    }

    // ---- Schreiben -----------------------------------------------------------------------------

    /// <summary>
    /// Schaltet Cooler Boost ein oder aus. Wie MSI Center liest sie zuerst das Register 0x98, ändert nur Bit 7
    /// und schreibt den Wert zurück; danach wird zur Kontrolle gelesen, ob der Controller den Wunsch übernommen hat.
    /// </summary>
    /// <param name="enabled">Wahr = Lüfter auf Maximum, falsch = zurück zur automatischen Regelung.</param>
    /// <param name="error">Bei Misserfolg der Grund; sonst leer.</param>
    /// <returns>Wahr, wenn der Controller den neuen Zustand bestätigt.</returns>
    public bool TrySetCoolerBoost(bool enabled, out string error)
    {
        lock (_lock)
        {
            error = "";
            if (_instance is null)
            {
                error = Error.Length > 0 ? Error : "Die MSI-Schnittstelle ist nicht geöffnet.";
                return false;
            }
            try
            {
                var thermal = Invoke("Get_Thermal", ThermalCoolerBoostCommand, Array.Empty<byte>());
                if (thermal[0] == 0)
                {
                    error = "Der Controller liefert den aktuellen Zustand nicht – es wird nichts verändert.";
                    return false;
                }

                // Nur Bit 7 ändern, alle anderen Bits des Registers bleiben, wie sie sind.
                var newValue = WithCoolerBoost(thermal[1], enabled);
                var written = Invoke("Set_Data", EcCoolerBoostRegister, new[] { newValue });
                if (written[0] == 0)
                {
                    error = "Der Controller hat den Schreibbefehl abgelehnt.";
                    return false;
                }

                // Kontrolle: Der Controller braucht einen Moment, bis das Register den neuen Wert zeigt.
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    Thread.Sleep(200);
                    if (ReadCoolerBoostLocked() == enabled)
                    {
                        return true;
                    }
                }
                error = "Der Controller hat den neuen Zustand nicht bestätigt (MSI Center könnte ihn zurücksetzen).";
                return false;
            }
            catch (Exception ex)
            {
                error = $"Schalten fehlgeschlagen: {ex.Message}";
                return false;
            }
        }
    }

    // ---- Feste Lüfterdrehzahl in Prozent --------------------------------------------------------

    /// <summary>
    /// Stellt beide Lüfter auf eine feste Drehzahl in Prozent (<see cref="FanPlan.MinPercent"/> bis 99; 100 wird über
    /// Cooler Boost geschaltet). Der Controller regelt die Lüfter nach einer Kennlinie mit sieben Stufen je Lüfter
    /// (Temperatur → Prozent). Eine „feste“ Drehzahl entsteht, indem alle sieben Stufen auf denselben Wert gesetzt werden
    /// und der Modus „eigene Kennlinie“ (Bit 7 im Register 0xD4) eingeschaltet wird – derselbe Weg wie bei der Funktion
    /// „Erweiterte Lüfter“ in MSI Center.
    /// <para>
    /// Sicherheit: Der Wert wird vor dem Schreiben gegen <see cref="FanPlan"/> geprüft (zu niedrige Werte werden abgewiesen).
    /// Vor dem ersten Eingriff wird der alte Zustand gesichert. Nach dem Schreiben wird jedes Register zurückgelesen; stimmt
    /// etwas nicht, wird der alte Zustand sofort wiederhergestellt.
    /// </para>
    /// </summary>
    /// <param name="percent">Gewünschte Drehzahl, 60 bis 99.</param>
    /// <param name="existingBackup">Sicherung aus einem früheren Aufruf (dann wird nicht neu gesichert); sonst null.</param>
    /// <param name="backup">Die Sicherung des Zustands vor dem Eingriff.</param>
    /// <param name="error">Bei Misserfolg der Grund; sonst leer.</param>
    /// <returns>Wahr, wenn der Controller die Werte übernommen hat.</returns>
    public bool TrySetFixedPercent(int percent, FanBackup? existingBackup, out FanBackup? backup, out string error)
    {
        backup = existingBackup;
        lock (_lock)
        {
            error = FanPlan.Validate(percent) ?? "";
            if (error.Length > 0)
            {
                return false;
            }
            if (FanPlan.UsesCoolerBoost(percent))
            {
                error = "100 % wird über Cooler Boost geschaltet, nicht über die Kennlinie.";
                return false;
            }
            if (_instance is null)
            {
                error = Error.Length > 0 ? Error : "Die MSI-Schnittstelle ist nicht geöffnet.";
                return false;
            }

            // Schutzabfrage: nur für getestete Controller-Plattformen schreiben (siehe FanSupport).
            var support = FanSupport.Evaluate(Firmware, Storage.LoadApprovedFirmware());
            if (!support.AllowsPercentControl)
            {
                error = support.Message;
                return false;
            }
            try
            {
                backup ??= ReadBackupLocked();
                if (backup is null)
                {
                    error = "Die aktuelle Lüfterkennlinie ist nicht lesbar – es wird nichts verändert.";
                    return false;
                }
                if (!FanPlan.IsPlausible(backup))
                {
                    error = "Die gelesene Lüfterkennlinie sieht ungewöhnlich aus (" + backup.Serialize() +
                            ") – die Registerbelegung dieses Geräts weicht wohl ab. Es wird nichts verändert.";
                    return false;
                }

                var value = (byte)percent;
                for (var i = 0; i < FanPlan.TableSize; i++)
                {
                    if (!WriteRegisterLocked((byte)(CpuTableStart + i), value) || !WriteRegisterLocked((byte)(GpuTableStart + i), value))
                    {
                        error = "Der Controller hat das Schreiben der Kennlinie abgelehnt.";
                        RestoreLocked(backup);
                        return false;
                    }
                }
                if (!WriteRegisterLocked(FanModeRegister, (byte)(backup.Mode | CustomCurveBit)))
                {
                    error = "Der Controller hat das Umschalten auf die eigene Kennlinie abgelehnt.";
                    RestoreLocked(backup);
                    return false;
                }

                // Kontrolle: alles zurücklesen. Der Controller übernimmt die Werte nicht immer sofort.
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    Thread.Sleep(150);
                    if (VerifyFixedLocked(value, backup.Mode))
                    {
                        return true;
                    }
                }
                error = "Der Controller hat die Kennlinie nicht übernommen – der alte Zustand wurde wiederhergestellt.";
                RestoreLocked(backup);
                return false;
            }
            catch (Exception ex)
            {
                error = $"Feste Drehzahl fehlgeschlagen: {ex.Message}";
                if (backup is not null)
                {
                    RestoreLocked(backup);
                }
                return false;
            }
        }
    }

    /// <summary>Liest beide Lüfterkennlinien und den Modus als Sicherung; null, wenn die Schnittstelle zu ist oder etwas nicht lesbar ist.</summary>
    public FanBackup? ReadBackup()
    {
        lock (_lock)
        {
            try
            {
                return _instance is null ? null : ReadBackupLocked();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Stellt die gesicherte Lüfterkennlinie und den Modus wieder her und prüft das Ergebnis.</summary>
    /// <param name="backup">Die Sicherung.</param>
    /// <param name="error">Bei Misserfolg der Grund; sonst leer.</param>
    /// <returns>Wahr, wenn alle Register wieder die gesicherten Werte haben.</returns>
    public bool TryRestoreBackup(FanBackup backup, out string error)
    {
        lock (_lock)
        {
            error = "";
            if (_instance is null)
            {
                error = Error.Length > 0 ? Error : "Die MSI-Schnittstelle ist nicht geöffnet.";
                return false;
            }
            try
            {
                if (RestoreLocked(backup))
                {
                    return true;
                }
                error = "Die ursprüngliche Lüfterkennlinie ließ sich nicht vollständig wiederherstellen.";
                return false;
            }
            catch (Exception ex)
            {
                error = $"Wiederherstellen fehlgeschlagen: {ex.Message}";
                return false;
            }
        }
    }

    /// <summary>
    /// Prüft, ob die eigene Kennlinie noch aktiv ist und alle Stufen den erwarteten Wert haben (Kurzprüfung: Modus und
    /// zwei Stufen), damit man merkt, wenn der Controller oder MSI Center die Einstellung zurückgesetzt hat.
    /// </summary>
    /// <param name="percent">Der eingestellte Wert.</param>
    public bool IsFixedPercentStillActive(int percent)
    {
        lock (_lock)
        {
            try
            {
                return _instance is not null
                    && (ReadRegisterLocked(FanModeRegister) & CustomCurveBit) != 0
                    && ReadRegisterLocked((byte)(CpuTableStart + 3)) == percent
                    && ReadRegisterLocked((byte)(GpuTableStart + 3)) == percent;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Liest beide Kennlinien und das Moduslregister (der Aufrufer hält die Sperre).</summary>
    private FanBackup? ReadBackupLocked()
    {
        var cpu = new byte[FanPlan.TableSize];
        var gpu = new byte[FanPlan.TableSize];
        for (var i = 0; i < FanPlan.TableSize; i++)
        {
            if (ReadRegisterLocked((byte)(CpuTableStart + i)) is not { } c || ReadRegisterLocked((byte)(GpuTableStart + i)) is not { } g)
            {
                return null;
            }
            cpu[i] = c;
            gpu[i] = g;
        }
        return ReadRegisterLocked(FanModeRegister) is { } mode ? new FanBackup(cpu, gpu, mode) : null;
    }

    /// <summary>Schreibt die gesicherten Werte zurück (zuerst den Modus, dann die Stufen) und prüft sie durch Zurücklesen.</summary>
    private bool RestoreLocked(FanBackup backup)
    {
        var ok = WriteRegisterLocked(FanModeRegister, backup.Mode);
        for (var i = 0; i < FanPlan.TableSize; i++)
        {
            ok &= WriteRegisterLocked((byte)(CpuTableStart + i), backup.Cpu[i]);
            ok &= WriteRegisterLocked((byte)(GpuTableStart + i), backup.Gpu[i]);
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Thread.Sleep(100);
            var back = ReadBackupLocked();
            if (back is not null && back.Mode == backup.Mode && back.Cpu.SequenceEqual(backup.Cpu) && back.Gpu.SequenceEqual(backup.Gpu))
            {
                return ok;
            }
        }
        return false;
    }

    /// <summary>Wahr, wenn beide Kennlinien überall <paramref name="value"/> enthalten und der Modus das Bit 7 trägt.</summary>
    private bool VerifyFixedLocked(byte value, byte originalMode)
    {
        for (var i = 0; i < FanPlan.TableSize; i++)
        {
            if (ReadRegisterLocked((byte)(CpuTableStart + i)) != value || ReadRegisterLocked((byte)(GpuTableStart + i)) != value)
            {
                return false;
            }
        }
        return ReadRegisterLocked(FanModeRegister) == (byte)(originalMode | CustomCurveBit);
    }

    /// <summary>Liest ein EC-Register (Get_Data); null, wenn der Controller einen Fehler meldet.</summary>
    private byte? ReadRegisterLocked(byte address)
    {
        var packet = Invoke("Get_Data", address, Array.Empty<byte>());
        return packet[0] > 0 ? packet[1] : null;
    }

    /// <summary>Schreibt ein EC-Register (Set_Data); wahr, wenn der Controller den Befehl angenommen hat.</summary>
    private bool WriteRegisterLocked(byte address, byte value) => Invoke("Set_Data", address, new[] { value })[0] > 0;

    // ---- Hilfsmethoden ---------------------------------------------------------------------------

    /// <summary>Liest den Cooler-Boost-Zustand; der Aufrufer hält bereits die Sperre. Null, wenn nicht lesbar.</summary>
    private bool? ReadCoolerBoostLocked()
    {
        var thermal = Invoke("Get_Thermal", ThermalCoolerBoostCommand, Array.Empty<byte>());
        return thermal[0] > 0 ? IsCoolerBoost(thermal[1]) : null;
    }

    /// <summary>
    /// Ruft eine WMI-Methode der MSI-Schnittstelle auf.
    /// </summary>
    /// <param name="method">Methodenname, z. B. „Get_Fan“.</param>
    /// <param name="command">Befehlsbyte (Byte 0 des Pakets); null bei Methoden ohne Eingabe (Get_WMI).</param>
    /// <param name="data">Nutzdaten ab Byte 1 (bei Schreibbefehlen).</param>
    /// <returns>Das Antwortpaket (32 Byte): Byte 0 = Status, ab Byte 1 die Daten.</returns>
    private byte[] Invoke(string method, byte? command, byte[] data)
    {
        if (command is null)
        {
            using var plain = _instance!.InvokeMethod(method, null, null);
            return ExtractBytes(plain);
        }

        using var inParams = _instance!.GetMethodParameters(method);
        using var packageClass = new ManagementClass(Scope, "Package_" + PackageSize, null);
        using var package = packageClass.CreateInstance();

        var bytes = new byte[PackageSize];
        bytes[0] = command.Value;
        Array.Copy(data, 0, bytes, 1, Math.Min(data.Length, PackageSize - 1));
        package["Bytes"] = bytes;
        inParams["Data"] = package;

        using var outParams = _instance.InvokeMethod(method, inParams, null);
        return ExtractBytes(outParams);
    }

    /// <summary>Holt die Bytes des Antwortpakets aus den Ausgabeparametern; ein leeres Paket, wenn keine da sind.</summary>
    private static byte[] ExtractBytes(ManagementBaseObject? outParams)
    {
        if (outParams?["Data"] is ManagementBaseObject data)
        {
            using (data)
            {
                if (data["Bytes"] is byte[] bytes && bytes.Length >= 5)
                {
                    return bytes;
                }
            }
        }
        return new byte[PackageSize];
    }
}
