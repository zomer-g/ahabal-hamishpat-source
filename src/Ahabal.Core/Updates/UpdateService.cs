using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>What the update mechanism is doing right now, and what it knows.</summary>
/// <param name="Phase">
/// One of <c>idle · checking · downloading · verifying · staged · failed · unconfigured</c>.
/// </param>
/// <param name="Contacting">
/// The address being fetched at this very moment, or null when nothing is in flight.
/// This is the indicator the banner is built on — it is non-null for exactly as long as a
/// request is open and not one moment longer.
/// </param>
public sealed record UpdateSnapshot(
    string CurrentVersion,
    string Phase,
    string? Message,
    string? Contacting,
    string FeedHost,
    bool AutoCheckEnabled,
    bool ChannelConfigured,
    string? ChannelProblem,
    long BytesReceived,
    long BytesTotal,
    DateTimeOffset? LastCheckAt,
    string LastOutcome,
    string? LastProblem,
    string? OfferedVersion,
    string? OfferedNotes,
    long OfferedSizeBytes,
    string? StagedVersion,
    string? StagedKeyFingerprint,
    string? ApplyProblem,
    string? AppliedVersion,
    DateTimeOffset? AppliedAt,
    string? ReleaseNotesSeenVersion,
    bool ReleaseNotesPending);

/// <summary>
/// Checking for a new version of the application, fetching it, and putting it where the next
/// launch will find it.
/// </summary>
/// <remarks>
/// Three rules shape this class, and they are the same three the rest of the application
/// runs on.
///
/// **A failed check is never "up to date".** The two are one keystroke apart in code and
/// nothing alike in meaning: one says the installation is current, the other says nobody
/// knows. A security fix that never arrived, reported under a green tick, is the update
/// mechanism's version of an empty case list.
///
/// **Every contact is visible while it happens and after it happened.**
/// <see cref="UpdateSnapshot.Contacting"/> carries the address for exactly as long as a
/// request is open, and <see cref="UpdateAccessLog"/> keeps the line afterwards. The first
/// is for the person watching the screen; the second is for the fact that an update check
/// runs as the window comes up, which is when nobody is.
///
/// **Nothing is applied that was not signed.** The manifest is verified as bytes before it
/// is parsed, and the package is verified against the digest inside that signed manifest.
/// There is no path through this class that installs anything without both.
/// </remarks>
public sealed class UpdateService
{
    /// <summary>How long an automatic check waits before asking again.</summary>
    /// <remarks>
    /// A day. Short enough that a fix reaches a working lawyer within one, long enough that
    /// opening the application ten times in a morning is ten launches and one contact —
    /// which matters because each contact is something the user is shown, and an indicator
    /// that appears constantly stops being read.
    /// </remarks>
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);

    /// <summary>How long a launch waits before asking again after a check that failed.</summary>
    /// <remarks>
    /// Much shorter than a day, because a failure is a claim about the moment rather than
    /// about the release: the network was down, or the host had not been updated yet. Held
    /// for a day, it went on telling the lawyer "could not check" about a server fixed minutes
    /// later. Not zero, because every contact is shown and logged, and a host that is down
    /// should not turn quick restarts into a row of identical failures. The check still runs
    /// only at launch, so this is a floor between launches and not a polling interval.
    /// </remarks>
    public static readonly TimeSpan FailedCheckRetryInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(20);

    private readonly Func<Settings> _settings;
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    private readonly bool _demoMode;

    // One at a time. A manual check pressed while the startup check is running would
    // otherwise download the same package twice into the same file.
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile string _phase = "idle";
    private volatile string? _message;
    private volatile string? _contacting;
    private long _bytesReceived;
    private long _bytesTotal;
    private CancellationTokenSource? _running;

    /// <param name="settings">Read on each call: the feed address and the switch can change
    /// while the application is open, and a captured copy would keep checking a host the
    /// user has just told it to stop using.</param>
    /// <param name="demoMode">
    /// True in the demo launcher, which reaches no network at all. An update check is the
    /// one thing in this application that contacts a server without being asked, so a demo
    /// mode that did it would be breaking the single promise it makes.
    /// </param>
    /// <param name="handlerFactory">Supplied by the tests, so they never reach the network.</param>
    public UpdateService(
        Func<Settings> settings,
        bool demoMode = false,
        Func<HttpMessageHandler>? handlerFactory = null)
    {
        _settings = settings;
        _demoMode = demoMode;
        _handlerFactory = handlerFactory;
    }

    /// <summary>Why this installation will not check, when it will not. Null when it will.</summary>
    public string? DisabledReason =>
        _demoMode
            ? "מצב הדגמה — התוכנה אינה פונה לשום שרת, כולל לבדיקת עדכונים."
            : ReleaseKeys.NotConfiguredReason;

    /// <summary>The version running now.</summary>
    public static string CurrentVersion =>
        typeof(UpdateService).Assembly.GetName().Version is { } v
            ? ReleaseManifest.Normalise(v).ToString(3)
            : "0.0.0";

    private static System.Version CurrentParsed =>
        typeof(UpdateService).Assembly.GetName().Version is { } v
            ? ReleaseManifest.Normalise(v)
            : new System.Version(0, 0, 0, 0);

    /// <summary>Everything a screen needs, live activity and remembered facts together.</summary>
    public UpdateSnapshot Snapshot()
    {
        var settings = _settings();
        var state = UpdateState.Load();

        return new UpdateSnapshot(
            CurrentVersion: CurrentVersion,
            Phase: ResolvePhase(state),
            Message: _message,
            Contacting: _contacting,
            FeedHost: UpdateFeed.DisplayHost(settings),
            AutoCheckEnabled: settings.AutoCheckForUpdates && !_demoMode,
            ChannelConfigured: ReleaseKeys.IsConfigured && !_demoMode,
            ChannelProblem: DisabledReason,
            BytesReceived: Interlocked.Read(ref _bytesReceived),
            BytesTotal: Interlocked.Read(ref _bytesTotal),
            LastCheckAt: state.LastCheckAt,
            LastOutcome: state.LastOutcome.ToString(),
            LastProblem: state.LastProblem,
            OfferedVersion: state.OfferedVersion,
            OfferedNotes: state.OfferedNotes,
            OfferedSizeBytes: state.OfferedSizeBytes,
            StagedVersion: state.StagedVersion,
            StagedKeyFingerprint: state.StagedKeyFingerprint,
            ApplyProblem: state.ApplyProblem,
            AppliedVersion: state.AppliedVersion,
            AppliedAt: state.AppliedAt,
            ReleaseNotesSeenVersion: state.ReleaseNotesSeenVersion,
            ReleaseNotesPending: ReleaseNotesPending(state, CurrentVersion));
    }

    /// <summary>
    /// Whether this installation is owed "what changed in this version".
    /// </summary>
    /// <remarks>
    /// Owed when the note last shown was for another version. The awkward case is a state
    /// file written before the note existed, where nothing has ever been shown: that machine
    /// was either just updated to this version — and is owed the note — or just installed,
    /// and has no earlier version to compare with. The apply step is what tells them apart,
    /// because it records the version it installed.
    /// </remarks>
    public static bool ReleaseNotesPending(UpdateState state, string currentVersion) =>
        state.ReleaseNotesSeenVersion is { } seen
            ? !string.Equals(seen, currentVersion, StringComparison.Ordinal)
            : string.Equals(state.AppliedVersion, currentVersion, StringComparison.Ordinal);

    /// <summary>
    /// Whether this launch should record the running version's note as seen without showing it.
    /// </summary>
    /// <remarks>
    /// A fresh install: nothing shown yet, and not put here by the update channel. Recorded
    /// silently so that the next version it updates to is owed its note — without this, the
    /// null would keep meaning "fresh install" for ever.
    /// </remarks>
    public static bool ShouldSettleReleaseNotesSilently(UpdateState state, string currentVersion) =>
        state.ReleaseNotesSeenVersion is null
        && !string.Equals(state.AppliedVersion, currentVersion, StringComparison.Ordinal);

    /// <summary>Settles a fresh install's note at launch. Touches only the state file.</summary>
    public void SettleReleaseNotes()
    {
        var state = UpdateState.Load();
        if (!ShouldSettleReleaseNotesSilently(state, CurrentVersion)) return;

        state.ReleaseNotesSeenVersion = CurrentVersion;
        state.Save();
    }

    /// <summary>Records the running version's note as shown. Returns the version recorded.</summary>
    public string MarkReleaseNotesSeen()
    {
        var state = UpdateState.Load();
        state.ReleaseNotesSeenVersion = CurrentVersion;
        state.Save();

        return CurrentVersion;
    }

    /// <summary>
    /// The phase, with what is on disk deciding it whenever nothing is in flight.
    /// </summary>
    /// <remarks>
    /// A staged version outranks an idle checker: the screen's most important sentence, once
    /// a package is down, is that a restart will install it — and that sentence has to
    /// survive the check that produced it finishing.
    /// </remarks>
    private string ResolvePhase(UpdateState state)
    {
        var live = _phase;
        if (live is not "idle") return live;

        if (_demoMode || !ReleaseKeys.IsConfigured) return "unconfigured";
        if (state.StagedVersion is not null) return "staged";
        if (state.LastOutcome == UpdateCheckOutcome.Failed) return "failed";
        return "idle";
    }

    /// <summary>Whether an automatic check is due, given the setting and the last one.</summary>
    public bool AutoCheckDue()
    {
        if (_demoMode || !ReleaseKeys.IsConfigured) return false;
        if (!_settings().AutoCheckForUpdates) return false;

        var state = UpdateState.Load();

        // Something already downloaded and waiting is the end of the road until it is
        // installed. Checking again would only find the same version and re-download it.
        if (state.StagedVersion is not null) return false;

        var wait = state.LastOutcome == UpdateCheckOutcome.Failed
            ? FailedCheckRetryInterval
            : AutoCheckInterval;

        return state.LastCheckAt is not { } last
               || DateTimeOffset.Now - last >= wait;
    }

    /// <summary>
    /// The launch-time check, if one is due. Never throws and never blocks the caller.
    /// </summary>
    /// <remarks>
    /// Fire-and-forget on purpose. Nothing about opening a case file depends on the release
    /// host being reachable, and a window that waits for one is a window that does not open
    /// when the machine is offline.
    /// </remarks>
    public void StartAutoCheck()
    {
        if (!AutoCheckDue()) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync(downloadIfAvailable: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RecordFailure($"בדיקת העדכונים נכשלה: {ex.Message}");
            }
        });
    }

    /// <summary>Stops a check or a download in flight. What was fetched so far is discarded.</summary>
    public bool Cancel()
    {
        var running = _running;
        if (running is null || running.IsCancellationRequested) return false;

        running.Cancel();
        return true;
    }

    /// <summary>
    /// Asks the release host what the newest version is, and fetches it when there is one.
    /// </summary>
    /// <param name="downloadIfAvailable">
    /// False for a check that only reports. The screen's "בדוק עכשיו" passes true, matching
    /// what the launch-time check does: a user told a new version exists, and then asked to
    /// press a second button to start a download they cannot inspect, learns nothing from
    /// the extra step.
    /// </param>
    public async Task<UpdateSnapshot> CheckAsync(
        bool downloadIfAvailable = true, CancellationToken ct = default)
    {
        // The manual button is refused here too, not only the automatic pass. A demo launch
        // that reached the network because someone pressed something would be a demo mode
        // that only mostly keeps its promise, which is no promise at all.
        if (DisabledReason is { } disabled)
        {
            _message = disabled;
            return Snapshot();
        }

        // Not queued: a second caller finding the first still working is told so rather than
        // starting a duplicate download once it finishes.
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return Snapshot();
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;

        try
        {
            var settings = _settings();
            var state = UpdateState.Load();

            var manifest = await FetchManifestAsync(settings, state, cts.Token).ConfigureAwait(false);
            if (manifest is null) return Snapshot();

            // A genuine manifest is not necessarily a current one. Past its expiry, or naming a
            // version older than the one installed, it says nothing true about whether this
            // installation is up to date — and "up to date" is exactly what it would otherwise
            // be read as. A failure instead, in words. docs/SECURITY-AUDIT.md, S7.
            if (manifest.IsExpired(DateTimeOffset.UtcNow))
            {
                RecordFailure(
                    $"קובץ פרטי הגרסה שהתקבל פג תוקף ב־{manifest.ExpiresAt:dd.MM.yyyy}. ייתכן שמוצג כאן קובץ " +
                    "ישן במקום העדכני, ולכן אי אפשר לקבוע שהתוכנה מעודכנת. אם שעון המחשב נכון, " +
                    "כדאי לבדוק שוב מאוחר יותר.");
                return Snapshot();
            }

            if (manifest.ParsedVersion! < CurrentParsed)
            {
                RecordFailure(
                    $"שרת העדכונים מציע את גרסה {manifest.Version}, ישנה מזו המותקנת ({CurrentVersion}). " +
                    "זה אינו מצב תקין, ולכן אי אפשר לקבוע שהתוכנה מעודכנת.");
                return Snapshot();
            }

            var newer = manifest.ParsedVersion! > CurrentParsed;

            state.OfferedVersion = manifest.Version;
            state.OfferedNotes = manifest.Notes;
            state.OfferedReleasedAt = manifest.ReleasedAt;
            state.OfferedSizeBytes = manifest.Package.SizeBytes;
            state.LastOutcome = newer ? UpdateCheckOutcome.Available : UpdateCheckOutcome.UpToDate;
            state.LastProblem = null;
            state.Save();

            if (!newer)
            {
                // The same version. An older one never reaches here: a downgrade is never
                // installed, and it is reported above as the anomaly it is rather than as
                // "up to date".
                _message = $"הגרסה המותקנת ({CurrentVersion}) היא העדכנית ביותר.";
                _phase = "idle";
                return Snapshot();
            }

            _message = $"קיימת גרסה חדשה: {manifest.Version}.";

            if (!downloadIfAvailable)
            {
                _phase = "idle";
                return Snapshot();
            }

            await DownloadAndStageAsync(manifest, state, cts.Token).ConfigureAwait(false);
            return Snapshot();
        }
        catch (OperationCanceledException)
        {
            _phase = "idle";
            _message = "הבדיקה בוטלה.";
            UpdateAccessLog.Record(
                UpdateFeed.BaseUrl(_settings()), "בוטל על ידי המשתמש");
            return Snapshot();
        }
        catch (Exception ex)
        {
            RecordFailure($"בדיקת העדכונים נכשלה: {ex.Message}");
            return Snapshot();
        }
        finally
        {
            _contacting = null;
            _running = null;
            _gate.Release();
        }
    }

    /// <summary>
    /// Fetches and verifies the manifest. Null when anything at all was wrong with it.
    /// </summary>
    private async Task<ReleaseManifest?> FetchManifestAsync(
        Settings settings, UpdateState state, CancellationToken ct)
    {
        var manifestUrl = UpdateFeed.ManifestUrl(settings);
        var signatureUrl = UpdateFeed.SignatureUrl(settings);

        if (manifestUrl is null || signatureUrl is null)
        {
            RecordFailure(
                $"כתובת מקור העדכונים בהגדרות ('{UpdateFeed.BaseUrl(settings)}') אינה כתובת " +
                "https תקינה, ולכן לא נעשתה שום פנייה.");
            return null;
        }

        _phase = "checking";
        _message = $"בודק אם קיימת גרסה חדשה — פונה אל {manifestUrl.Host}";
        Interlocked.Exchange(ref _bytesReceived, 0);
        Interlocked.Exchange(ref _bytesTotal, 0);

        state.LastCheckAt = DateTimeOffset.Now;
        state.LastUrl = manifestUrl.ToString();
        state.Save();

        using var http = CreateClient(ManifestTimeout);

        byte[] manifestBytes;
        string signatureText;

        try
        {
            manifestBytes = await GetBytesAsync(http, manifestUrl, MaxManifestBytes, ct)
                .ConfigureAwait(false);
            signatureText = System.Text.Encoding.UTF8.GetString(
                await GetBytesAsync(http, signatureUrl, MaxManifestBytes, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The client's own timeout, not the user's cancellation. Named separately
            // because "the server did not answer in thirty seconds" and "you pressed stop"
            // are different things to be told.
            RecordFailure($"השרת {manifestUrl.Host} לא ענה בתוך {ManifestTimeout.TotalSeconds:0} שניות.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            UpdateAccessLog.Record(manifestUrl.ToString(), $"נכשל: {ex.Message}");
            RecordFailure($"לא ניתן היה לפנות אל {manifestUrl.Host}: {ex.Message}");
            return null;
        }
        finally
        {
            _contacting = null;
        }

        // Bytes first, parsing second. Nothing that arrived over the network is allowed to
        // reach a parser before a trusted key has vouched for it exactly as it is.
        var signature = ManifestSignature.Verify(manifestBytes, signatureText);
        if (!signature.Verified)
        {
            UpdateAccessLog.Record(manifestUrl.ToString(), $"נדחה: {signature.Problem}");
            RecordFailure(signature.Problem!);
            return null;
        }

        if (!ReleaseManifest.TryParse(manifestBytes, out var manifest, out var problem))
        {
            UpdateAccessLog.Record(manifestUrl.ToString(), $"נדחה: {problem}");
            RecordFailure(problem);
            return null;
        }

        UpdateAccessLog.Record(
            manifestUrl.ToString(),
            $"נבדק — הגרסה בשרת {manifest.Version}, המותקנת {CurrentVersion}",
            manifestBytes.Length);

        _signatureKey = signature.KeyFingerprint;
        _manifestBytes = manifestBytes;
        _signatureText = signatureText;
        return manifest;
    }

    private string? _signatureKey;

    // The verified manifest exactly as it arrived, kept for an install that needs an
    // administrator: that step trusts nothing it did not check itself. See ElevatedUpdate.
    private byte[]? _manifestBytes;
    private string? _signatureText;

    /// <summary>A manifest is a few hundred bytes; this is four orders of magnitude of slack.</summary>
    private const int MaxManifestBytes = 64 * 1024;

    /// <summary>
    /// Downloads the package, checks it against the signed digest, and unpacks it.
    /// </summary>
    /// <remarks>
    /// Nothing touches the installed application here. The result is a folder under the data
    /// directory and a line in the state file; the swap itself happens at the next launch,
    /// in <see cref="UpdateApplier"/>, when nothing is running out of the folder being
    /// replaced.
    /// </remarks>
    private async Task DownloadAndStageAsync(
        ReleaseManifest manifest, UpdateState state, CancellationToken ct)
    {
        var url = new Uri(manifest.Package.Url);

        _phase = "downloading";
        _message = $"מוריד גרסה {manifest.Version} מ־{url.Host}";
        Interlocked.Exchange(ref _bytesReceived, 0);
        Interlocked.Exchange(ref _bytesTotal, manifest.Package.SizeBytes);

        Directory.CreateDirectory(AppPaths.UpdatesDirectory);

        using var http = CreateClient(DownloadTimeout);

        try
        {
            await DownloadToFileAsync(http, url, manifest.Package.SizeBytes, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            UpdateAccessLog.Record(url.ToString(), $"ההורדה נכשלה: {ex.Message}");
            RecordFailure($"הורדת הגרסה נכשלה: {ex.Message}");
            return;
        }
        finally
        {
            _contacting = null;
        }

        _phase = "verifying";
        _message = "מאמת את החבילה שהורדה";

        var digest = await UpdatePackage.Sha256Async(UpdatePackage.DownloadPath, ct).ConfigureAwait(false);

        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(digest),
                System.Text.Encoding.ASCII.GetBytes(manifest.Package.Sha256)))
        {
            UpdatePackage.Discard();
            UpdateAccessLog.Record(url.ToString(), "נדחה: טביעת האצבע של החבילה אינה תואמת");
            RecordFailure(
                "החבילה שהורדה אינה תואמת לטביעת האצבע החתומה. הקובץ שונה בדרך, וההתקנה " +
                "בוטלה. שום דבר בתוכנה לא הוחלף.");
            return;
        }

        UpdateAccessLog.Record(
            url.ToString(), $"הורדה הושלמה ואומתה — גרסה {manifest.Version}",
            manifest.Package.SizeBytes);

        _message = "פורס את החבילה";

        try
        {
            var staged = UpdatePackage.Unpack(UpdatePackage.DownloadPath);

            if (!UpdatePackage.LooksInstallable(staged, InstalledExecutableName))
            {
                UpdatePackage.Discard();
                RecordFailure(
                    "החבילה שהורדה אינה מכילה תוכנית להרצה, ולכן לא נפרסה. " +
                    "שום דבר בתוכנה לא הוחלף.");
                return;
            }
        }
        catch (InvalidDataException ex)
        {
            UpdatePackage.Discard();
            RecordFailure(ex.Message);
            return;
        }

        // The archive has done its job and is 75MB. Keeping it would double the cost of an
        // update on a disk that also holds a court archive.
        //
        // Except where the installation is in a folder only an administrator can write. There
        // the step that installs re-checks the package itself, from the archive and the signed
        // manifest — so those are kept until it has run.
        try
        {
            if (ElevatedUpdate.NeedsElevation(AppContext.BaseDirectory) &&
                _manifestBytes is not null && _signatureText is not null)
            {
                ElevatedUpdate.KeepForVerification(
                    AppPaths.UpdatesDirectory, UpdatePackage.DownloadPath, _manifestBytes, _signatureText);
            }
            else
            {
                File.Delete(UpdatePackage.DownloadPath);
            }
        }
        catch (IOException)
        {
        }

        state.StagedVersion = manifest.Version;
        state.StagedAt = DateTimeOffset.Now;
        state.StagedKeyFingerprint = _signatureKey;
        state.ApplyAttempts = 0;
        state.ApplyProblem = null;
        state.Save();

        _phase = "staged";
        _message = $"גרסה {manifest.Version} מוכנה ותותקן בהפעלה הבאה של התוכנה.";
    }

    /// <summary>The file name the shell is published under. Used to sanity-check a package.</summary>
    public const string InstalledExecutableName = ElevatedUpdate.InstalledExecutableName;

    /// <summary>
    /// Streams a response to disk, refusing to exceed the length the signed manifest declared.
    /// </summary>
    /// <remarks>
    /// The cap is enforced against the bytes as they arrive rather than checked afterwards.
    /// A server that keeps sending would otherwise fill the disk that holds the lawyer's
    /// case archive before anything got a chance to disagree with it.
    /// </remarks>
    private async Task DownloadToFileAsync(
        HttpClient http, Uri url, long expectedBytes, CancellationToken ct)
    {
        _contacting = url.ToString();

        using var response = await http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(
            UpdatePackage.DownloadPath, FileMode.Create, FileAccess.Write, FileShare.None);

        var buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;

            total += read;

            if (total > expectedBytes)
            {
                throw new HttpRequestException(
                    "החבילה גדולה ממה שהוצהר בקובץ החתום, וההורדה נעצרה.");
            }

            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            Interlocked.Exchange(ref _bytesReceived, total);
        }

        if (total != expectedBytes)
        {
            throw new HttpRequestException(
                $"ההורדה הסתיימה אחרי {total} בתים במקום {expectedBytes} — הקובץ קטוע.");
        }
    }

    private async Task<byte[]> GetBytesAsync(
        HttpClient http, Uri url, int maxBytes, CancellationToken ct)
    {
        // Set before the request and cleared by the caller's finally. The window in which
        // this is non-null is exactly the window in which a socket to the release host is
        // open, which is what makes the banner an indicator rather than a decoration.
        _contacting = url.ToString();

        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        // Read up to the limit and no further. Reading the whole answer first and measuring it
        // afterwards lets a hostile host send gigabytes into memory before the check runs.
        if (response.Content.Headers.ContentLength > maxBytes) throw TooLong(url);

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[8192];

        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > maxBytes) throw TooLong(url);
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();

        static HttpRequestException TooLong(Uri url) =>
            new($"התשובה מ־{url.Host} ארוכה מכפי שקובץ פרטי גרסה יכול להיות.");
    }

    /// <summary>
    /// The HTTP client, deliberately as anonymous as an HTTP client can be.
    /// </summary>
    /// <remarks>
    /// No cookie container, no credentials, no default proxy credentials, and a User-Agent
    /// carrying the product and its version and nothing else. An update check is the only
    /// unprompted outbound request this application makes, and what it discloses is
    /// therefore worth stating exactly: that a copy of this program of this version looked
    /// for a newer one. Not who is using it, not which cases are open, not the smart card —
    /// none of which is reachable from here even by accident, because none of it is
    /// attached.
    /// </remarks>
    private HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = _handlerFactory?.Invoke() ?? new SocketsHttpHandler
        {
            UseCookies = false,
            UseProxy = true,
            AllowAutoRedirect = true,
            // The release host redirects onto its asset storage, and one hop each for the
            // manifest, the signature and the package is the shape of that. .NET refuses an
            // https→http redirect on its own, so the scheme cannot be downgraded along the way.
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };

        var client = new HttpClient(handler, disposeHandler: _handlerFactory is null)
        {
            Timeout = timeout,
        };

        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("AhabalHaMishpat", CurrentVersion));
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };

        return client;
    }

    /// <summary>
    /// Writes a failure down as a failure — in the state, in the log, and on the screen.
    /// </summary>
    /// <remarks>
    /// The one thing this must never do is leave <see cref="UpdateState.LastOutcome"/>
    /// reading <see cref="UpdateCheckOutcome.UpToDate"/>. A check that did not complete has
    /// established nothing about the installed version, and a screen that says otherwise is
    /// a promise made on no evidence.
    /// </remarks>
    private void RecordFailure(string problem)
    {
        var state = UpdateState.Load();
        state.LastCheckAt = DateTimeOffset.Now;
        state.LastOutcome = UpdateCheckOutcome.Failed;
        state.LastProblem = problem;
        state.Save();

        _phase = "failed";
        _message = problem;
    }
}
