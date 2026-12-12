using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;

namespace GamingHub.App.Services;

/// <summary>Status eines einzelnen Diagnose-Schritts.</summary>
public enum DiagnosticStatus
{
    Ok,
    Warn,
    Fail,
    Info
}

/// <summary>Ein einzelner, für die Oberfläche aufbereiteter Diagnose-Schritt.</summary>
public sealed class NetworkDiagnosticsCheck
{
    public string Name { get; init; } = string.Empty;
    public string Glyph { get; init; } = "•";
    public DiagnosticStatus Status { get; init; }
    public string Detail { get; init; } = string.Empty;
    public int LatencyMs { get; init; } = -1;

    public string StatusText => Status switch
    {
        DiagnosticStatus.Ok => "OK",
        DiagnosticStatus.Warn => "Hinweis",
        DiagnosticStatus.Fail => "Problem",
        _ => "Info"
    };

    public string StatusColor => Status switch
    {
        DiagnosticStatus.Ok => "#4ADE80",
        DiagnosticStatus.Warn => "#FACC15",
        DiagnosticStatus.Fail => "#F87171",
        _ => "#38BDF8"
    };

    public string LatencyText => LatencyMs >= 0 ? $"{LatencyMs} ms" : "–";
}

/// <summary>Ergebnis einer kompletten DNS-/Netzwerk-Diagnose.</summary>
public sealed class NetworkDiagnosticsResult
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public bool IsElevated { get; init; }
    public List<NetworkDiagnosticsCheck> Checks { get; } = new();
    public List<string> Recommendations { get; } = new();
    public string VerdictTitle { get; set; } = "Diagnose abgeschlossen";
    public string VerdictText { get; set; } = string.Empty;
    public string VerdictColor { get; set; } = "#8B91AC";
    public string RawOutput { get; set; } = string.Empty;

    public bool HasRawOutput => !string.IsNullOrWhiteSpace(RawOutput);
    public bool HasRecommendations => Recommendations.Count > 0;
    public string TimestampText => Timestamp.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    public string RecommendationsText => string.Join(
        Environment.NewLine,
        Recommendations.Select((r, i) => $"{i + 1}. {r}"));
}

/// <summary>
/// Führt bei Internet-Störungen automatisch eine DNS- und Netzwerk-Diagnose aus.
/// Die Messungen selbst laufen sprachunabhängig über .NET-APIs (Ping, UDP-DNS,
/// TCP 443). Zusätzlich können die klassischen Windows-Befehle (ipconfig,
/// nslookup, tracert …) in einem erhöhten, versteckten Hilfsprozess gesammelt
/// und als Rohausgabe angezeigt werden.
/// </summary>
public sealed class NetworkDiagnosticsService
{
    private static readonly string[] PublicDnsServers = { "1.1.1.1", "8.8.8.8" };
    private static readonly string[] ResolveHosts = { "www.google.com", "www.cloudflare.com" };

    /// <summary>
    /// Windows-Konsolenprogramme (ipconfig, nslookup, ping …) schreiben auch bei
    /// umgeleiteter Ausgabe in der OEM-Codepage des Systems – unabhängig von
    /// „chcp 65001“. Deshalb wird hier mit genau dieser Codepage gelesen, sonst
    /// werden Umlaute zu Ersatzzeichen („Primärres“ → „Prim<?>res“).
    /// </summary>
    private static readonly Encoding ConsoleEncoding = CreateConsoleEncoding();

    private static Encoding CreateConsoleEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(
                System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }
    private static readonly (string Host, string Display)[] TcpTargets =
    {
        ("1.1.1.1", "Cloudflare DNS (1.1.1.1)"),
        ("8.8.8.8", "Google DNS (8.8.8.8)"),
        ("www.cloudflare.com", "cloudflare.com")
    };

    private readonly SemaphoreSlim _runLock = new(1, 1);
    private DateTimeOffset _lastRunUtc = DateTimeOffset.MinValue;

    public event Action<NetworkDiagnosticsResult>? Completed;

    public bool IsRunning { get; private set; }
    public NetworkDiagnosticsResult? LastResult { get; private set; }
    public DateTimeOffset LastRunUtc => _lastRunUtc;

    /// <summary>Mindestabstand zwischen zwei automatischen Diagnosen.</summary>
    public TimeSpan AutoCooldown { get; set; } = TimeSpan.FromMinutes(3);

    public bool CanAutoRun => !IsRunning &&
                              DateTimeOffset.UtcNow - _lastRunUtc >= AutoCooldown;

    /// <summary>
    /// Startet eine Diagnose. <paramref name="elevated"/> sammelt zusätzlich die
    /// Rohausgabe der Windows-Befehle über einen erhöhten Hilfsprozess.
    /// </summary>
    public async Task<NetworkDiagnosticsResult> RunAsync(
        bool elevated = false,
        bool flushDns = false,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IsRunning = true;
            _lastRunUtc = DateTimeOffset.UtcNow;

            var result = new NetworkDiagnosticsResult
            {
                Timestamp = DateTimeOffset.UtcNow,
                IsElevated = elevated
            };

            progress?.Report("Netzwerkadapter wird geprüft…");
            var adapter = GetActiveAdapter();
            string? localIp = GetLocalIpv4(adapter);
            string? gateway = GetGatewayIp(adapter);
            string? configuredDns = GetDnsServerIp(adapter);

            result.Checks.Add(new NetworkDiagnosticsCheck
            {
                Name = "Netzwerkadapter",
                Glyph = "🔌",
                Status = adapter is null ? DiagnosticStatus.Fail : DiagnosticStatus.Ok,
                Detail = adapter is null
                    ? "Kein aktiver LAN-/WLAN-Adapter gefunden."
                    : $"{adapter.Name} · {FormatSpeed(adapter.Speed)}"
            });

            result.Checks.Add(new NetworkDiagnosticsCheck
            {
                Name = "IP-Adresse",
                Glyph = "📍",
                Status = localIp is null ? DiagnosticStatus.Fail : DiagnosticStatus.Ok,
                Detail = localIp is null
                    ? "Keine IPv4-Adresse – DHCP hat keine Adresse vergeben."
                    : localIp
            });

            bool gatewayAttempted = !string.IsNullOrWhiteSpace(gateway);
            var gatewayPing = gatewayAttempted
                ? await PingHostAsync(gateway!, cancellationToken).ConfigureAwait(false)
                : (Ok: false, LatencyMs: -1);
            result.Checks.Add(new NetworkDiagnosticsCheck
            {
                Name = "Gateway / Router",
                Glyph = "🏠",
                Status = !gatewayAttempted
                    ? DiagnosticStatus.Fail
                    : gatewayPing.Ok ? DiagnosticStatus.Ok : DiagnosticStatus.Fail,
                Detail = !gatewayAttempted
                    ? "Kein Standard-Gateway eingetragen."
                    : gateway!,
                LatencyMs = gatewayPing.LatencyMs
            });

            result.Checks.Add(new NetworkDiagnosticsCheck
            {
                Name = "DNS-Server",
                Glyph = "🧾",
                Status = string.IsNullOrWhiteSpace(configuredDns)
                    ? DiagnosticStatus.Warn
                    : DiagnosticStatus.Info,
                Detail = string.IsNullOrWhiteSpace(configuredDns)
                    ? "Kein DNS-Server in Windows konfiguriert."
                    : configuredDns!
            });

            // Systemauflösung (nutzt den in Windows eingestellten Resolver)
            progress?.Report("Namensauflösung wird geprüft…");
            var systemResolve = await ResolveAsync("www.google.com", cancellationToken)
                .ConfigureAwait(false);
            result.Checks.Add(new NetworkDiagnosticsCheck
            {
                Name = "Namensauflösung (Windows)",
                Glyph = "🧭",
                Status = systemResolve.Ok ? DiagnosticStatus.Ok : DiagnosticStatus.Fail,
                Detail = systemResolve.Detail,
                LatencyMs = systemResolve.LatencyMs
            });

            // Direkte UDP-DNS-Abfragen an den eigenen und an öffentliche Server.
            progress?.Report("DNS-Server werden direkt abgefragt…");
            var dnsTargets = new List<string>();
            if (!string.IsNullOrWhiteSpace(configuredDns))
                dnsTargets.Add(configuredDns!);
            foreach (var server in PublicDnsServers)
                if (!dnsTargets.Contains(server))
                    dnsTargets.Add(server);

            var dnsResults = await Task.WhenAll(dnsTargets.Select(async server =>
            {
                var value = await QueryDnsAsync(server, "www.google.com", cancellationToken)
                    .ConfigureAwait(false);
                return (Server: server, value.Ok, value.LatencyMs, value.Detail);
            })).ConfigureAwait(false);

            bool configuredDnsOk = false;
            bool publicDnsOk = false;
            foreach (var item in dnsResults)
            {
                result.Checks.Add(new NetworkDiagnosticsCheck
                {
                    Name = $"DNS-Abfrage {item.Server}",
                    Glyph = "🔍",
                    Status = item.Ok ? DiagnosticStatus.Ok : DiagnosticStatus.Fail,
                    Detail = item.Detail,
                    LatencyMs = item.LatencyMs
                });

                bool isConfigured = string.Equals(item.Server, configuredDns, StringComparison.OrdinalIgnoreCase);
                if (isConfigured && item.Ok) configuredDnsOk = true;
                if (!isConfigured && item.Ok) publicDnsOk = true;
            }

            // TCP 443: prüft die reine IP-Erreichbarkeit und zusätzlich DNS+TCP
            // über einen Hostnamen. So lässt sich ein DNS- von einem
            // Internet-/Firewall-Problem unterscheiden.
            progress?.Report("Internetverbindung (TCP 443) wird geprüft…");
            var tcpResults = await Task.WhenAll(TcpTargets.Select(async target =>
            {
                var value = await Tcp443Async(target.Host, cancellationToken).ConfigureAwait(false);
                return (target.Host, target.Display, value.Ok, value.LatencyMs, value.Detail);
            })).ConfigureAwait(false);

            bool tcpIpOk = false;
            bool tcpHostOk = false;
            foreach (var item in tcpResults)
            {
                result.Checks.Add(new NetworkDiagnosticsCheck
                {
                    Name = $"TCP 443 · {item.Display}",
                    Glyph = "🔒",
                    Status = item.Ok ? DiagnosticStatus.Ok : DiagnosticStatus.Fail,
                    Detail = item.Detail,
                    LatencyMs = item.LatencyMs
                });

                if (IPAddress.TryParse(item.Host, out _))
                {
                    if (item.Ok) tcpIpOk = true;
                }
                else if (item.Ok)
                {
                    tcpHostOk = true;
                }
            }

            if (elevated)
            {
                progress?.Report("Administrator-Diagnose läuft… (UAC bestätigen)");
                var elevatedResult = await RunElevatedHelperAsync(flushDns, cancellationToken)
                    .ConfigureAwait(false);
                result.RawOutput = string.IsNullOrWhiteSpace(elevatedResult.Output)
                    ? "Keine Ausgabe vom Administrator-Helfer erhalten."
                    : elevatedResult.Output;
                result.Checks.Add(new NetworkDiagnosticsCheck
                {
                    Name = flushDns ? "Admin-Befehle + DNS-Cache" : "Admin-Befehle",
                    Glyph = "🛡",
                    Status = elevatedResult.Ok ? DiagnosticStatus.Info : DiagnosticStatus.Warn,
                    Detail = elevatedResult.Ok
                        ? "ipconfig, nslookup, tracert, route … wurden gesammelt."
                        : "Administrator-Diagnose wurde abgebrochen oder war nicht erfolgreich."
                });
            }

            BuildVerdict(
                result,
                adapter is not null,
                localIp is not null,
                gatewayAttempted,
                gatewayPing.Ok,
                systemResolve.Ok,
                !string.IsNullOrWhiteSpace(configuredDns),
                configuredDnsOk,
                publicDnsOk,
                tcpIpOk,
                tcpHostOk);

            LastResult = result;
            progress?.Report("Diagnose abgeschlossen.");

            try { Completed?.Invoke(result); }
            catch { /* Ein Abonnent darf die Diagnose nicht stören. */ }

            return result;
        }
        finally
        {
            IsRunning = false;
            _runLock.Release();
        }
    }

    // ---------------------------------------------------------------
    // Bewertung: „Woran liegt es?“
    // ---------------------------------------------------------------

    private static void BuildVerdict(
        NetworkDiagnosticsResult result,
        bool hasAdapter,
        bool hasLocalIp,
        bool gatewayAttempted,
        bool gatewayOk,
        bool systemDnsOk,
        bool hasConfiguredDns,
        bool configuredDnsOk,
        bool publicDnsOk,
        bool tcpIpOk,
        bool tcpHostOk)
    {
        void Verdict(string title, string text, string color, params string[] recommendations)
        {
            result.VerdictTitle = title;
            result.VerdictText = text;
            result.VerdictColor = color;
            result.Recommendations.Clear();
            foreach (var recommendation in recommendations)
                if (!string.IsNullOrWhiteSpace(recommendation) &&
                    !result.Recommendations.Contains(recommendation))
                    result.Recommendations.Add(recommendation);
        }

        if (!hasAdapter)
        {
            Verdict("Kein aktiver Netzwerkadapter",
                "Windows meldet keinen aktiven LAN- oder WLAN-Adapter. Ohne Adapter kann weder der Router noch das Internet erreicht werden.",
                "#F87171",
                "WLAN am Gerät einschalten bzw. LAN-Kabel prüfen.",
                "Im Geräte-Manager unter „Netzwerkadapter“ nach deaktivierten oder fehlerhaften Adaptern sehen.",
                "Router/Modem kurz vom Strom trennen und neu starten.");
            return;
        }

        if (!hasLocalIp)
        {
            Verdict("Keine IP-Adresse vom Router",
                "Der Adapter ist aktiv, hat aber keine IPv4-Adresse erhalten. Meist ist DHCP gestört, das Kabel defekt oder der Router noch nicht bereit.",
                "#F87171",
                "LAN-Kabel fest einstecken oder WLAN neu verbinden.",
                "Router 30 Sekunden vom Strom trennen und neu starten.",
                "In den Windows-Netzwerkeinstellungen „IP-Adresse automatisch beziehen“ aktivieren.");
            return;
        }

        if (!gatewayAttempted || !gatewayOk)
        {
            Verdict("Router nicht erreichbar",
                "Der PC hat eine IP-Adresse, erreicht aber den Router (Gateway) nicht. Das Problem liegt im lokalen Netz – nicht beim Internetanbieter.",
                "#F87171",
                "Router neu starten und LAN-Kabel/WLAN-Verbindung prüfen.",
                "Testweise ein anderes Gerät im selben Netz verbinden.",
                "VPN- oder Virtual-Adapter kurz deaktivieren, falls sie die Route stören.");
            return;
        }

        if (hasConfiguredDns && !configuredDnsOk && publicDnsOk)
        {
            Verdict("DNS-Server des Routers antwortet nicht",
                "Der Router ist erreichbar und öffentliche DNS-Server (1.1.1.1 / 8.8.8.8) antworten. Nur der in Windows eingestellte DNS-Server reagiert nicht – daher schlagen Webseiten fehl, obwohl Internet da ist.",
                "#FB923C",
                "DNS-Cache leeren: „ipconfig /flushdns“ (Admin-Diagnose-Button).",
                "DNS in Windows testweise auf 1.1.1.1 und 8.8.8.8 umstellen.",
                "Im Router die DNS-Einstellungen prüfen oder den Router neu starten.");
            return;
        }

        if (!systemDnsOk && !configuredDnsOk && !publicDnsOk)
        {
            if (tcpIpOk)
            {
                Verdict("DNS-Auflösung gestört",
                    "Das Internet ist über IP-Adressen erreichbar, aber Domainnamen werden nicht aufgelöst. Ursache ist fast immer ein DNS-Problem – lokal, im Router oder beim Anbieter.",
                    "#FB923C",
                    "DNS-Cache leeren und Windows-DNS-Dienst prüfen („Dnscache“).",
                    "DNS testweise auf 1.1.1.1 und 8.8.8.8 stellen.",
                    "Router neu starten; bleibt es dabei, beim Internetanbieter nach einer DNS-Störung fragen.");
            }
            else
            {
                Verdict("Internetverbindung unterbrochen",
                    "Der Router ist erreichbar, aber weder DNS noch eine externe IP-Adresse antworten. Das deutet auf eine Störung zwischen Router und Internetanbieter hin.",
                    "#F87171",
                    "Router/Modem neu starten und 2–3 Minuten warten.",
                    "Prüfen, ob andere Geräte im Netz ebenfalls offline sind.",
                    "Bei anhaltender Störung den Internetanbieter kontaktieren.");
            }
            return;
        }

        if (!tcpIpOk)
        {
            Verdict("Internet blockiert (Firewall, VPN oder Anbieter)",
                "DNS funktioniert, aber ausgehende Verbindungen auf Port 443 zu öffentlichen IP-Adressen scheitern. Häufig blockieren Firewall, VPN, Proxy oder eine Captive-Portal-Anmeldung den Datenverkehr.",
                "#FB923C",
                "VPN/Proxy testweise deaktivieren und Firewall-Regeln prüfen.",
                "Im Browser eine HTTP-Seite öffnen – ggf. Captive-Portal-Anmeldung abschließen.",
                "Router neu starten; bleibt Port 443 blockiert, Internetanbieter kontaktieren.");
            return;
        }

        if (!tcpHostOk)
        {
            Verdict("DNS liefert unbrauchbare Adressen",
                "Einzelne IP-Adressen sind erreichbar, aber der Verbindungsaufbau über einen Domainnamen scheitert. Das spricht für falsche oder veraltete DNS-Antworten bzw. ein Captive Portal.",
                "#FB923C",
                "DNS-Cache leeren und Verbindung neu aufbauen.",
                "Router-DNS prüfen oder testweise 1.1.1.1 / 8.8.8.8 verwenden.");
            return;
        }

        Verdict("Keine DNS- oder Netzwerkstörung erkennbar",
            "Adapter, Router, DNS und ausgehende Verbindungen reagieren normal. Wenn nur eine einzelne App offline ist, liegt es vermutlich an deren Proxy-/VPN-Einstellung oder an einem Captive Portal.",
            "#4ADE80",
            "Falls das Problem bleibt: App neu starten und „Rohausgabe anzeigen“ prüfen.",
            "Bei nur einer betroffenen Webseite kann auch ein Cookie-/Cache-Problem vorliegen.");
    }

    // ---------------------------------------------------------------
    // Netzwerk-Messungen (sprachunabhängig)
    // ---------------------------------------------------------------

    private static async Task<(bool Ok, int LatencyMs)> PingHostAsync(
        string host, CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new Ping();
            long total = 0;
            int success = 0;
            for (var i = 0; i < 3; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var reply = await ping.SendPingAsync(host, 1500)
                        .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken)
                        .ConfigureAwait(false);
                    if (reply.Status == IPStatus.Success)
                    {
                        success++;
                        total += reply.RoundtripTime;
                    }
                }
                catch
                {
                    // Nächsten Versuch probieren.
                }
            }

            return success > 0
                ? (true, (int)(total / success))
                : (false, -1);
        }
        catch
        {
            return (false, -1);
        }
    }

    private static async Task<(bool Ok, int LatencyMs, string Detail)> ResolveAsync(
        string host, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host)
                .WaitAsync(TimeSpan.FromSeconds(4), cancellationToken)
                .ConfigureAwait(false);
            sw.Stop();
            var ipv4 = addresses.FirstOrDefault(a =>
                a.AddressFamily == AddressFamily.InterNetwork);
            return (
                addresses.Length > 0,
                (int)sw.ElapsedMilliseconds,
                ipv4 is null
                    ? $"{host} → keine IPv4-Adresse"
                    : $"{host} → {ipv4}");
        }
        catch (OperationCanceledException)
        {
            return (false, -1, "Zeitüberschreitung bei der Namensauflösung");
        }
        catch (Exception ex)
        {
            return (false, -1, "Namensauflösung fehlgeschlagen: " + ex.Message);
        }
    }

    private static async Task<(bool Ok, int LatencyMs, string Detail)> QueryDnsAsync(
        string server, string host, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!IPAddress.TryParse(server, out var serverIp))
                return (false, -1, "Ungültige DNS-Server-Adresse");

            var query = BuildDnsQuery(host, (ushort)Random.Shared.Next(ushort.MaxValue));
            using var udp = new UdpClient();
            await udp.SendAsync(query, query.Length, serverIp.ToString(), 53)
                .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken)
                .ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(2500));
            var response = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            sw.Stop();

            var (ok, rcode, addresses) = ParseDnsResponse(response.Buffer);
            if (rcode != 0)
                return (false, (int)sw.ElapsedMilliseconds,
                    $"DNS-Fehler (RCODE {rcode})");

            if (!ok || addresses.Count == 0)
                return (false, (int)sw.ElapsedMilliseconds,
                    "DNS-Antwort ohne IPv4-Adresse");

            return (true, (int)sw.ElapsedMilliseconds,
                $"{host} → {string.Join(", ", addresses.Take(3))}");
        }
        catch (OperationCanceledException)
        {
            return (false, -1, "Zeitüberschreitung (2,5 s)");
        }
        catch (Exception ex)
        {
            return (false, -1, ex.Message);
        }
    }

    private static async Task<(bool Ok, int LatencyMs, string Detail)> Tcp443Async(
        string host, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, 443)
                .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken)
                .ConfigureAwait(false);
            sw.Stop();
            return (true, (int)sw.ElapsedMilliseconds, $"{host}:443 erreichbar");
        }
        catch (OperationCanceledException)
        {
            return (false, -1, "Zeitüberschreitung (3 s)");
        }
        catch (Exception ex)
        {
            return (false, -1, ex.InnerException?.Message ?? ex.Message);
        }
    }

    private static byte[] BuildDnsQuery(string host, ushort id)
    {
        var buffer = new List<byte>(64)
        {
            (byte)(id >> 8), (byte)(id & 0xFF),
            0x01, 0x00,             // Standardabfrage, Rekursion erwünscht
            0x00, 0x01,             // 1 Frage
            0x00, 0x00, 0x00, 0x00, // keine Antworten/Autoritäten/Zusätze
            0x00, 0x00
        };

        foreach (var label in host.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            var length = Math.Min(bytes.Length, 63);
            buffer.Add((byte)length);
            for (var i = 0; i < length; i++)
                buffer.Add(bytes[i]);
        }

        buffer.Add(0x00);       // Ende des Namens
        buffer.Add(0x00); buffer.Add(0x01); // QTYPE A
        buffer.Add(0x00); buffer.Add(0x01); // QCLASS IN
        return buffer.ToArray();
    }

    private static (bool Ok, int RCode, List<string> Addresses) ParseDnsResponse(byte[] data)
    {
        if (data.Length < 12)
            return (false, -1, new List<string>());

        var rcode = data[3] & 0x0F;
        var questionCount = (data[4] << 8) | data[5];
        var answerCount = (data[6] << 8) | data[7];
        var pos = 12;

        for (var i = 0; i < questionCount && pos < data.Length; i++)
        {
            SkipDnsName(data, ref pos);
            pos += 4; // QTYPE + QCLASS
        }

        var addresses = new List<string>();
        for (var i = 0; i < answerCount && pos + 10 <= data.Length; i++)
        {
            SkipDnsName(data, ref pos);
            if (pos + 10 > data.Length)
                break;

            var type = (data[pos] << 8) | data[pos + 1];
            var dataLength = (data[pos + 8] << 8) | data[pos + 9];
            pos += 10;

            if (pos + dataLength > data.Length)
                break;

            if (type == 1 && dataLength == 4)
                addresses.Add($"{data[pos]}.{data[pos + 1]}.{data[pos + 2]}.{data[pos + 3]}");

            pos += dataLength;
        }

        return (rcode == 0 && addresses.Count > 0, rcode, addresses);
    }

    private static void SkipDnsName(byte[] data, ref int pos)
    {
        while (pos < data.Length)
        {
            var length = data[pos];
            if (length == 0)
            {
                pos++;
                return;
            }

            if ((length & 0xC0) == 0xC0)
            {
                pos += 2;
                return;
            }

            pos += length + 1;
        }
    }

    // ---------------------------------------------------------------
    // Adapter-/Netzwerkdaten
    // ---------------------------------------------------------------

    private static NetworkInterface? GetActiveAdapter()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or
                                NetworkInterfaceType.Tunnel) &&
                            !IsVirtualAdapter(n))
                .OrderByDescending(HasIpv4Gateway)
                .ThenByDescending(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or
                    NetworkInterfaceType.Wireless80211)
                .ThenByDescending(n => n.Speed)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasIpv4Gateway(NetworkInterface adapter)
    {
        try
        {
            return adapter.GetIPProperties().GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !g.Address.Equals(IPAddress.Any));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsVirtualAdapter(NetworkInterface adapter)
    {
        var text = adapter.Name + " " + adapter.Description;
        return text.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("hyper-v", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("vmware", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("virtualbox", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("tap-", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("vpn", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("loopback", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetLocalIpv4(NetworkInterface? adapter)
    {
        try
        {
            return adapter?.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                ?.Address.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string? GetGatewayIp(NetworkInterface? preferred = null)
    {
        try
        {
            var adapter = preferred ?? GetActiveAdapter();
            if (adapter is not null)
            {
                var gateway = adapter.GetIPProperties().GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !g.Address.Equals(IPAddress.Any));
                if (gateway is not null)
                    return gateway.Address.ToString();
            }

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || IsVirtualAdapter(ni))
                    continue;
                var gateway = ni.GetIPProperties().GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !g.Address.Equals(IPAddress.Any));
                if (gateway is not null)
                    return gateway.Address.ToString();
            }
        }
        catch { }
        return null;
    }

    private static string? GetDnsServerIp(NetworkInterface? preferred = null)
    {
        try
        {
            var adapter = preferred ?? GetActiveAdapter();
            if (adapter is not null)
            {
                var dns = adapter.GetIPProperties().DnsAddresses
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (dns is not null)
                    return dns.ToString();
            }

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || IsVirtualAdapter(ni))
                    continue;
                var dns = ni.GetIPProperties().DnsAddresses
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (dns is not null)
                    return dns.ToString();
            }
        }
        catch { }
        return null;
    }

    private static string FormatSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0)
            return "Geschwindigkeit unbekannt";
        var mbit = bitsPerSecond / 1_000_000.0;
        return mbit >= 1000
            ? $"{mbit / 1000:0.#} Gbit/s"
            : $"{mbit:0.#} Mbit/s";
    }

    // ---------------------------------------------------------------
    // Erhöhter Helfer (Windows-Befehle im Hintergrund)
    // ---------------------------------------------------------------

    private static async Task<(bool Ok, string Output)> RunElevatedHelperAsync(
        bool flushDns, CancellationToken cancellationToken)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return (false, "Programmpfad konnte nicht ermittelt werden.");

        var resultFile = Path.Combine(
            Path.GetTempPath(),
            $"gaminghub-netdiag-{Guid.NewGuid():N}.txt");

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            var helperArgs = $"--net-diag \"{resultFile}\"" +
                             (flushDns ? " --flush-dns" : string.Empty);

            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet",
                    StringComparison.OrdinalIgnoreCase))
            {
                var assembly = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrWhiteSpace(assembly))
                    return (false, "Assembly-Pfad konnte nicht ermittelt werden.");
                startInfo.Arguments = $"\"{assembly}\" {helperArgs}";
            }
            else
            {
                startInfo.Arguments = helperArgs;
            }

            using var process = Process.Start(startInfo);
            if (process is null)
                return (false, "Administrator-Helfer konnte nicht gestartet werden.");

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            var output = File.Exists(resultFile)
                ? await File.ReadAllTextAsync(resultFile, cancellationToken).ConfigureAwait(false)
                : string.Empty;

            return (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output), output);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Administrator-Freigabe wurde abgebrochen.");
        }
        catch (OperationCanceledException)
        {
            return (false, "Administrator-Diagnose wurde abgebrochen.");
        }
        catch (Exception ex)
        {
            return (false, "Administrator-Diagnose fehlgeschlagen: " + ex.Message);
        }
        finally
        {
            try { File.Delete(resultFile); } catch { }
        }
    }

    /// <summary>
    /// Wird im erhöhten Hilfsprozess ausgeführt (Argument <c>--net-diag</c>).
    /// Startet eine versteckte cmd.exe und sammelt die Rohausgabe der typischen
    /// Windows-Netzwerkbefehle. Die Ausgabe wird in <paramref name="resultFile"/>
    /// geschrieben und anschließend von der normalen App gelesen.
    /// </summary>
    public static void RunElevatedHelper(string resultFile, bool flushDns)
    {
        if (string.IsNullOrWhiteSpace(resultFile))
            return;

        var output = new StringBuilder();
        output.AppendLine("=== Gaming Hub Netzwerk-Diagnose (Administrator) ===");
        output.AppendLine("Zeit: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"));
        output.AppendLine();

        var gateway = GetGatewayIp();
        var commands = new List<(string Title, string Command)>
        {
            ("IP-Konfiguration", "ipconfig /all"),
            ("DNS-Server", "netsh interface ip show dns"),
            ("Netzwerk-Interfaces", "netsh interface ip show config"),
            ("Routing-Tabelle", "route print -4"),
            ("ARP-Tabelle", "arp -a"),
            ("nslookup (System-DNS)", "nslookup -timeout=3 www.google.com"),
            ("nslookup (Cloudflare)", "nslookup -timeout=3 www.google.com 1.1.1.1"),
            ("nslookup (Google)", "nslookup -timeout=3 www.google.com 8.8.8.8")
        };

        if (!string.IsNullOrWhiteSpace(gateway))
            commands.Insert(5, ("Ping Gateway", $"ping -n 3 -w 1000 {gateway}"));

        commands.Add(("Ping Cloudflare", "ping -n 3 -w 1000 1.1.1.1"));
        commands.Add(("Ping Google", "ping -n 3 -w 1000 8.8.8.8"));
        commands.Add(("Traceroute", "tracert -d -h 10 -w 600 1.1.1.1"));

        if (flushDns)
            commands.Add(("DNS-Cache leeren", "ipconfig /flushdns"));

        foreach (var (title, command) in commands)
        {
            output.AppendLine($"### {title}");
            output.AppendLine($"> {command}");
            var text = RunCmd(command, TimeSpan.FromSeconds(30));
            if (text.Length > 16000)
                text = text[..16000] + "\n… (gekürzt)";
            output.AppendLine(text.TrimEnd());
            output.AppendLine();
        }

        try
        {
            File.WriteAllText(resultFile, output.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // Der Aufrufer behandelt eine fehlende Datei als Fehler.
        }
    }

    private static string RunCmd(string command, TimeSpan timeout)
    {
        try
        {
            var startInfo = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = ConsoleEncoding,
                StandardErrorEncoding = ConsoleEncoding,
                Arguments = $"/d /s /c \"{command} 2>&1\""
            };

            using var process = Process.Start(startInfo);
            if (process is null)
                return "(Prozess konnte nicht gestartet werden)";

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { process.Kill(true); } catch { }
                return "(Zeitüberschreitung)";
            }

            var text = stdout.GetAwaiter().GetResult();
            var error = stderr.GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(error) ? text : text + "\n" + error;
        }
        catch (Exception ex)
        {
            return "(Fehler: " + ex.Message + ")";
        }
    }
}
