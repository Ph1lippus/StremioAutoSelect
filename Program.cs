using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace Trackist.StremioAutoSelect;

internal static class Program
{
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Trackist",
        "StremioAutoSelect");

    private static int Main()
    {
        Directory.CreateDirectory(DataDirectory);
        var logger = new DiagnosticLog(Path.Combine(DataDirectory, "logs"));
        var settingsPath = Path.Combine(DataDirectory, "settings.json");

        Settings settings;
        try
        {
            settings = Settings.Load(settingsPath);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidDataException)
        {
            logger.Write("ERROR", $"Could not load settings: {exception.Message}");
            return 1;
        }

        using var mutex = new Mutex(true, @"Local\Trackist.StremioAutoSelect", out var firstInstance);
        if (!firstInstance)
        {
            logger.Write("INFO", "Another helper instance is already running; exiting.");
            return 0;
        }

        logger.Write("INFO", "Stremio Auto-Select started.");
        if (settings.AllowedProviders.Length == 0)
        {
            logger.Write("WARN", "No providers are configured; automatic selection is disabled.");
        }

        var monitor = new StremioMonitor(settings, logger);
        var settingsLastWrite = File.GetLastWriteTimeUtc(settingsPath);
        while (true)
        {
            var currentWrite = File.GetLastWriteTimeUtc(settingsPath);
            if (currentWrite != settingsLastWrite)
            {
                try
                {
                    var reloaded = Settings.Load(settingsPath);
                    settings = reloaded;
                    monitor.UpdateSettings(settings);
                    settingsLastWrite = currentWrite;
                    logger.Write("INFO", "Settings reloaded.");
                    if (settings.AllowedProviders.Length == 0)
                    {
                        logger.Write("WARN", "No providers are configured; automatic selection is disabled.");
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    logger.Write("WARN", $"Could not reload settings yet; will retry: {exception.Message}");
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException)
                {
                    settingsLastWrite = currentWrite;
                    logger.Write("WARN", $"Could not reload settings; keeping previous settings: {exception.Message}");
                }
            }

            monitor.Poll();
            Thread.Sleep(settings.PollIntervalMilliseconds);
        }
    }
}

internal sealed class Settings
{
    public string[] AllowedProviders { get; init; } = [];
    public int TimeoutSeconds { get; init; } = 45;
    public int ResultsSettleSeconds { get; init; } = 3;
    public int PollIntervalMilliseconds { get; init; } = 500;

    public IReadOnlySet<string> ProviderSet { get; private set; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static Settings Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Settings file not found at '{path}'. Copy settings.example.json to that location.");
        }

        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Settings file is empty or invalid.");

        if (settings.TimeoutSeconds is < 5 or > 600)
        {
            throw new InvalidDataException("TimeoutSeconds must be between 5 and 600.");
        }

        if (settings.ResultsSettleSeconds is < 1 or > 30)
        {
            throw new InvalidDataException("ResultsSettleSeconds must be between 1 and 30.");
        }

        if (settings.PollIntervalMilliseconds is < 100 or > 5000)
        {
            throw new InvalidDataException("PollIntervalMilliseconds must be between 100 and 5000.");
        }

        if (settings.AllowedProviders is null || settings.AllowedProviders.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException("AllowedProviders must be an array of non-empty provider names.");
        }

        settings.ProviderSet = new HashSet<string>(
            settings.AllowedProviders.Select(provider => provider.Trim()),
            StringComparer.OrdinalIgnoreCase);
        return settings;
    }
}

internal sealed class DiagnosticLog
{
    private readonly string _directory;
    private readonly object _lock = new();

    public DiagnosticLog(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(_directory);
    }

    public void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.Now:O} [{level}] {message}{Environment.NewLine}";
        lock (_lock)
        {
            File.AppendAllText(
                Path.Combine(_directory, $"{DateTime.Now:yyyy-MM-dd}.log"),
                line,
                Encoding.UTF8);
        }
    }
}

internal sealed class StremioMonitor
{
    private static readonly Regex ContentPathPattern = new(
        @"/(?<type>movie|series)/(?<id>[^/?#]+)/(?<item>[^/?#]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private Settings _settings;
    private readonly DiagnosticLog _log;
    private RequestState? _request;
    private bool _stremioWasRunning;
    private bool _playerWasActive;

    public StremioMonitor(Settings settings, DiagnosticLog log)
    {
        _settings = settings;
        _log = log;
    }

    public void UpdateSettings(Settings settings)
    {
        _settings = settings;
    }

    public void Poll()
    {
        try
        {
            var window = FindStremioWindow();
            if (window is null)
            {
                if (_stremioWasRunning)
                {
                    _log.Write("INFO", "Stremio window closed; pending selection cleared.");
                }

                _stremioWasRunning = false;
                _request = null;
                return;
            }

            if (!_stremioWasRunning)
            {
                _log.Write("INFO", $"Stremio detected (process {window.ProcessId}).");
            }

            _stremioWasRunning = true;
            ProcessSnapshot(window);
        }
        catch (ElementNotAvailableException exception)
        {
            _log.Write("WARN", $"Stremio UI changed during inspection: {exception.Message}");
            ClearUnfinishedRequest();
        }
        catch (COMException exception)
        {
            _log.Write("WARN", $"Windows UI Automation failed: {exception.Message}");
            ClearUnfinishedRequest();
        }
        catch (Win32Exception exception)
        {
            _log.Write("WARN", $"Windows could not inspect the Stremio process: {exception.Message}");
            ClearUnfinishedRequest();
        }
    }

    private void ClearUnfinishedRequest()
    {
        if (_request?.Finished != true)
        {
            _request = null;
        }
    }

    private void ProcessSnapshot(StremioWindow window)
    {
        if (HasActivePlayback(window.Element))
        {
            if (!_playerWasActive)
            {
                _log.Write("INFO", "Visible Stremio playback controls detected; automatic selection is paused.");
            }

            _playerWasActive = true;
            _request = null;
            return;
        }

        if (_playerWasActive)
        {
            _log.Write("INFO", "Stremio playback controls are no longer visible.");
        }

        _playerWasActive = false;
        var snapshot = ReadSnapshot(window.Element);
        if (snapshot is null)
        {
            if (_request is not null)
            {
                _log.Write("INFO", "Stream results are no longer visible; pending selection cleared.");
            }

            _request = null;
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var contentKey = snapshot.Rows
            .Select(row => TryGetContentKey(row.PlayerUri))
            .FirstOrDefault(key => key is not null);

        if (_request is null || _request.ProcessId != window.ProcessId || _request.WindowHandle != window.Handle)
        {
            _request = new RequestState(window.ProcessId, window.Handle, now);
            _log.Write("INFO", "Stremio stream results detected.");
        }
        else if (contentKey is not null && _request.ContentKey is not null
            && !string.Equals(contentKey, _request.ContentKey, StringComparison.Ordinal))
        {
            _request = new RequestState(window.ProcessId, window.Handle, now);
            _log.Write("INFO", "A different Stremio item appeared; monitoring its results.");
        }

        if (contentKey is not null && _request.ContentKey is null)
        {
            _request.ContentKey = contentKey;
        }

        if (_request.Finished)
        {
            return;
        }

        if (now - _request.StartedAt >= TimeSpan.FromSeconds(_settings.TimeoutSeconds))
        {
            _request.Finished = true;
            _log.Write("WARN", "Timed out waiting for a stable, identifiable result list; leaving Stremio untouched.");
            return;
        }

        if (snapshot.Rows.Count == 0 || contentKey is null)
        {
            _request.ResultFingerprint = null;
            return;
        }

        var fingerprint = Fingerprint(snapshot);
        if (!string.Equals(fingerprint, _request.ResultFingerprint, StringComparison.Ordinal))
        {
            _request.ResultFingerprint = fingerprint;
            _request.StableSince = now;
            return;
        }

        if (now - _request.StableSince < TimeSpan.FromSeconds(_settings.ResultsSettleSeconds))
        {
            return;
        }

        if (_settings.ProviderSet.Count == 0)
        {
            _request.Finished = true;
            _log.Write("WARN", "No authorized providers are configured; leaving Stremio open for manual selection.");
            return;
        }

        if (_settings.ProviderSet.Any(
            provider => !snapshot.ProviderGroups.Contains(provider, StringComparer.OrdinalIgnoreCase)))
        {
            return;
        }

        var candidate = snapshot.Rows.FirstOrDefault(row => _settings.ProviderSet.Contains(row.Provider));
        if (candidate is null)
        {
            _request.Finished = true;
            _log.Write("INFO", $"No eligible result found among {snapshot.Rows.Count} accessible stream result(s).");
            return;
        }

        var latestWindow = FindStremioWindow();
        if (latestWindow is null
            || latestWindow.ProcessId != window.ProcessId
            || latestWindow.Handle != window.Handle
            || HasActivePlayback(latestWindow.Element))
        {
            _request = null;
            return;
        }

        var latestSnapshot = ReadSnapshot(latestWindow.Element);
        if (latestSnapshot is null
            || !string.Equals(Fingerprint(latestSnapshot), fingerprint, StringComparison.Ordinal)
            || !string.Equals(
                latestSnapshot.Rows.Select(row => TryGetContentKey(row.PlayerUri))
                    .FirstOrDefault(key => key is not null),
                contentKey,
                StringComparison.Ordinal)
            || _settings.ProviderSet.Any(
                provider => !latestSnapshot.ProviderGroups.Contains(provider, StringComparer.OrdinalIgnoreCase)))
        {
            _request.ResultFingerprint = null;
            _request.StableSince = now;
            return;
        }

        var latestCandidate = latestSnapshot.Rows.FirstOrDefault(
            row => _settings.ProviderSet.Contains(row.Provider));
        if (latestCandidate is null)
        {
            _request.Finished = true;
            _log.Write("INFO", "The eligible result disappeared before selection; leaving Stremio untouched.");
            return;
        }

        if (!string.Equals(latestCandidate.Provider, candidate.Provider, StringComparison.Ordinal)
            || !string.Equals(latestCandidate.PlayerUri, candidate.PlayerUri, StringComparison.Ordinal)
            || !string.Equals(latestCandidate.Name, candidate.Name, StringComparison.Ordinal))
        {
            _request.ResultFingerprint = null;
            _request.StableSince = now;
            return;
        }

        if (!latestCandidate.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
        {
            _request.Finished = true;
            _log.Write(
                "ERROR",
                $"The first eligible result from '{latestCandidate.Provider}' exposes no UI Automation InvokePattern; no click was attempted.");
            return;
        }

        _request.Finished = true;
        _log.Write(
            "INFO",
            $"Selecting the first eligible UI Automation stream result from '{latestCandidate.Provider}'.");
        ((InvokePattern)pattern).Invoke();
        _log.Write("INFO", "Stream result selected through UI Automation.");
    }

    private static StremioWindow? FindStremioWindow()
    {
        foreach (var process in Process.GetProcessesByName("stremio-shell-ng"))
        {
            using (process)
            {
                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero
                        || !process.MainWindowTitle.Contains("Stremio", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return new StremioWindow(
                        process.Id,
                        handle,
                        AutomationElement.FromHandle(handle));
                }
                catch (InvalidOperationException)
                {
                    // The app can exit while its window is being enumerated.
                }
            }
        }

        return null;
    }

    private static StreamSnapshot? ReadSnapshot(AutomationElement window)
    {
        var streamGroups = window.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "Streams"));

        AutomationElement? streams = null;
        foreach (AutomationElement element in streamGroups)
        {
            if (element.Current.ControlType == ControlType.Group)
            {
                streams = element;
                break;
            }
        }

        if (streams is null)
        {
            return null;
        }

        var rows = new List<StreamRow>();
        var providerGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WalkStreams(streams, streams, null, rows, providerGroups);
        return new StreamSnapshot(rows, providerGroups);
    }

    private static bool HasActivePlayback(AutomationElement window)
    {
        var buttons = window.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        var playbackButtonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Pause",
            "Pause playback",
            "Stop playback",
            "Exit player",
            "Close player"
        };

        return buttons.Cast<AutomationElement>().Any(button =>
            !button.Current.IsOffscreen && playbackButtonNames.Contains(button.Current.Name.Trim()));
    }

    private static void WalkStreams(
        AutomationElement element,
        AutomationElement streamsRoot,
        string? provider,
        ICollection<StreamRow> rows,
        ISet<string> providerGroups)
    {
        var currentProvider = provider;
        if (!ReferenceEquals(element, streamsRoot)
            && element.Current.ControlType == ControlType.Group)
        {
            var groupName = element.Current.Name.Trim();
            if (groupName.Length > 0)
            {
                currentProvider = groupName;
                providerGroups.Add(groupName);
            }
        }

        if (element.Current.ControlType == ControlType.Hyperlink
            && currentProvider is not null
            && element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern)
            && Uri.TryCreate(((ValuePattern)valuePattern).Current.Value, UriKind.Absolute, out var playerUri)
            && IsStremioPlayerUri(playerUri))
        {
            rows.Add(new StreamRow(currentProvider, element.Current.Name, playerUri.AbsoluteUri, element));
            return;
        }

        var children = element.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (AutomationElement child in children)
        {
            WalkStreams(child, streamsRoot, currentProvider, rows, providerGroups);
        }
    }

    private static bool IsStremioPlayerUri(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "web.stremio.com", StringComparison.OrdinalIgnoreCase)
            && uri.Fragment.StartsWith("#/player/", StringComparison.Ordinal);
    }

    private static string? TryGetContentKey(string playerUri)
    {
        if (!Uri.TryCreate(playerUri, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var fragment = Uri.UnescapeDataString(uri.Fragment);
        var match = ContentPathPattern.Match(fragment);
        return match.Success
            ? $"{match.Groups["type"].Value}/{match.Groups["id"].Value}/{match.Groups["item"].Value}"
            : null;
    }

    private static string Fingerprint(StreamSnapshot snapshot)
    {
        var material = string.Join(
            "\n",
            snapshot.ProviderGroups.OrderBy(group => group, StringComparer.OrdinalIgnoreCase)
                .Select(group => $"group\0{group}")
                .Concat(snapshot.Rows.Select(row => $"row\0{row.Provider}\0{row.Name}\0{row.PlayerUri}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private sealed record StremioWindow(int ProcessId, IntPtr Handle, AutomationElement Element);
    private sealed record StreamSnapshot(IReadOnlyList<StreamRow> Rows, IReadOnlySet<string> ProviderGroups);
    private sealed record StreamRow(
        string Provider,
        string Name,
        string PlayerUri,
        AutomationElement Element);

    private sealed class RequestState(int processId, IntPtr windowHandle, DateTimeOffset startedAt)
    {
        public int ProcessId { get; } = processId;
        public IntPtr WindowHandle { get; } = windowHandle;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public string? ContentKey { get; set; }
        public string? ResultFingerprint { get; set; }
        public DateTimeOffset StableSince { get; set; } = startedAt;
        public bool Finished { get; set; }
    }
}
