namespace Ahabal.Core.Storage;

/// <summary>
/// User settings. Encrypted at rest — it carries the lawyer's ת.ז. and certificate
/// thumbprint, neither of which belongs in a plaintext file.
/// </summary>
public sealed class Settings
{
    /// <summary>Thumbprint of the chosen smart-card certificate.</summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>The lawyer's ת.ז., sent as UserId in every request.</summary>
    public string? UserId { get; set; }

    /// <summary>
    /// How this installation reaches נט המשפט: <see cref="AuthModes.Card"/> or
    /// <see cref="AuthModes.NationalId"/>. Null until the first-run wizard asks.
    /// </summary>
    /// <remarks>
    /// Set only through <c>POST /api/auth/mode</c>, never through the general settings save —
    /// an older settings form must not be able to switch the engine, the profile and every
    /// source underneath the lawyer by saving a checkbox. Switching takes a restart.
    /// </remarks>
    public string? AuthMode { get; set; }

    /// <summary>
    /// The mode in effect: the one chosen, or <see cref="AuthModes.Card"/> for an installation
    /// that chose a certificate before modes existed. Null when nothing has been chosen.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? EffectiveAuthMode =>
        AuthMode is AuthModes.Card or AuthModes.NationalId
            ? AuthMode
            : string.IsNullOrWhiteSpace(CertificateThumbprint) ? null : AuthModes.Card;

    /// <summary>Whether this installation works through national identity, with no card at all.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesNationalId => EffectiveAuthMode == AuthModes.NationalId;

    /// <summary>
    /// When a national-identity sign-in last completed on this machine. Null if none ever has.
    /// </summary>
    /// <remarks>
    /// A date and nothing else: no user name, no ת.ז., no token. The session itself lives in the
    /// browser's own profile, where the court's site put it; this is only what lets the first-run
    /// gate tell "chosen" from "set up".
    /// </remarks>
    public DateTimeOffset? NationalIdSignedInAt { get; set; }

    /// <summary>
    /// The letterhead details — who is filing, and how the court reaches them.
    ///
    /// They belong to the lawyer rather than to any case, and they head every motion filed
    /// in every one of them, so they are entered once here rather than typed into each
    /// export. Nothing derives them: נט המשפט knows the licence number and the name, and
    /// nothing anywhere knows the office address or the fax.
    /// </summary>
    public string? LawyerName { get; set; }

    public string? LawyerLicence { get; set; }
    public string? LawyerAddress { get; set; }
    public string? LawyerPhone { get; set; }
    public string? LawyerFax { get; set; }

    /// <summary>"default" or "high-contrast" (SC 1.4.8).</summary>
    public string Theme { get; set; } = "default";

    /// <summary>100, 125 or 150 (SC 1.4.8 / 1.4.4).</summary>
    public int TextScale { get; set; } = 100;

    /// <summary>Explicit motion opt-out, on top of the OS prefers-reduced-motion setting.</summary>
    public bool ReduceMotion { get; set; }

    // CacheDocuments and DocumentRetentionDays lived here until 0.5.5. Neither was read
    // anywhere: documents were saved by the sync and by the background sweep whatever the
    // first said, and nothing ever deleted by age. A screen that promised both was the
    // §7 failure in its plainest form, so they went — FetchDocumentsInBackground is the
    // one switch, and deletion is per case, by hand. Old settings files still carry the
    // two keys; the reader ignores names it does not know.

    /// <summary>
    /// Whether to also collect from the נט המשפט web portal after an API sync.
    ///
    /// This costs a second PIN entry, and that is not a bug to be fixed. Two separate TLS
    /// clients reach נט המשפט — this process for the SOAP interface, and the browser
    /// engine in its own process for the portal — and this card holds no PIN cache, so
    /// each handshake raises its own prompt. The only honest options are to warn before it
    /// happens and to let the lawyer decline it, which is what this is.
    ///
    /// On by default: the portal is the only source for a case's name and for a hearing
    /// that has not sat yet.
    /// </summary>
    public bool CollectFromPortal { get; set; } = true;

    /// <summary>
    /// Whether to keep filling the archive in the background once a sync has finished.
    ///
    /// A sync collects the lists quickly and then stops, which leaves a case screen that
    /// knows a document exists and cannot show it — every plea and motion needing its own
    /// wait, one at a time, at the moment the lawyer wants to read it. With this on, the
    /// remaining documents are fetched afterwards, quietly: the API's first because they
    /// are the real files and carry a text layer, then the portal's, which arrive as page
    /// images and have to be assembled.
    ///
    /// It yields to anything the user asks for, and it paces itself — the portal
    /// rate-limits, and a sweep that raced through it would trip that and look like a
    /// portal that had stopped working.
    ///
    /// On by default, and worth stating plainly: it means court documents accumulate on
    /// this machine without being asked for individually. See docs/PRIVACY.md.
    /// </summary>
    public bool FetchDocumentsInBackground { get; set; } = true;

    /// <summary>
    /// Which identity to act as in נט המשפט, by the portal's own value for it.
    ///
    /// One card can be several people there — a lawyer, an association they represent, the
    /// private person behind both — and the portal shows a different set of cases under
    /// each. Null leaves whichever identity the portal defaults to, which is what happened
    /// before this existed.
    /// </summary>
    public string? PortalIdentity { get; set; }

    /// <summary>
    /// The chosen identity's name, kept so the screen can say who it is acting as without
    /// reaching נט המשפט to look the number up.
    /// </summary>
    public string? PortalIdentityLabel { get; set; }

    /// <summary>
    /// Sync every tracked case when the application starts, rather than waiting for each
    /// one to be opened.
    ///
    /// Off by default. It is a real amount of work — the lists and then the documents of
    /// every case being followed — and starting it unasked on a machine that has just been
    /// switched on is a decision the lawyer should make rather than inherit.
    /// </summary>
    public bool SyncOnStartup { get; set; }

    /// <summary>
    /// Whether the read-only local API is opened to other processes on this machine.
    ///
    /// Off by default. On, Kestrel listens on a second, fixed loopback port and a consumer
    /// holding <see cref="LocalApiToken"/> may read `/api/local/v1` — read it, and nothing
    /// else: no sync, no settings, no נט המשפט. The per-launch token of the shell is a
    /// different mechanism and is untouched by this.
    /// </summary>
    public bool LocalApiEnabled { get; set; }

    /// <summary>
    /// The fixed port for the integration surface. 8714 — deliberately not 8712 (the CRM)
    /// and not 8931 (courtreq), so the three local systems never fight over a socket.
    /// </summary>
    public int LocalApiPort { get; set; } = 8714;

    /// <summary>
    /// The integration token, minted in settings by an explicit click and revocable the
    /// same way. Stored here — which is DPAPI at rest — and never written to the discovery
    /// file, the logs or a command line. The consumer receives it by the user copying it,
    /// like any API key.
    /// </summary>
    public string? LocalApiToken { get; set; }

    /// <summary>
    /// Whether the application may ask the release host, by itself, whether a newer version
    /// exists.
    /// </summary>
    /// <remarks>
    /// On by default, and it is the only thing in this application that reaches a server
    /// nobody asked it to reach. That is defensible for one reason and one reason only: this
    /// program authenticates with a smart card and holds privileged court material, so a
    /// security fix that waits for the lawyer to go looking for it is a fix that does not
    /// arrive. The obligation that comes with it is visibility, not silence — every contact
    /// is announced while it happens and written to
    /// <see cref="Updates.UpdateAccessLog"/> whether or not anyone was watching, and this
    /// switch turns the whole thing off with nothing left running behind it.
    /// </remarks>
    public bool AutoCheckForUpdates { get; set; } = true;

    /// <summary>
    /// Where to look, when the built-in address is not the right one.
    /// </summary>
    /// <remarks>
    /// Null for every normal installation, which then uses
    /// <see cref="Updates.UpdateFeed.DefaultBaseUrl"/>. Pointing this elsewhere does not
    /// widen what will be installed: the signature is checked against a key compiled into
    /// this executable, so a different host can only ever serve the same author's releases.
    /// It exists for testing a release before publishing it, and for the day the host has to
    /// move.
    /// </remarks>
    public string? UpdateFeedUrl { get; set; }

    public static Settings Load() => ProtectedStore.Read<Settings>(AppPaths.SettingsFile) ?? new Settings();

    public void Save() => ProtectedStore.Write(AppPaths.SettingsFile, this);

    /// <summary>
    /// Mints an integration key: 32 random bytes, base64url, prefixed <c>ahl_</c>.
    /// </summary>
    /// <remarks>
    /// The prefix is for the human holding it. A key pasted into the wrong field of the
    /// wrong system is a support call that starts with "it says forbidden", and one that
    /// says what it belongs to ends it. base64url because this value travels in a header
    /// and gets copied through fields that would mangle <c>+</c> and <c>/</c>.
    /// </remarks>
    public static string NewLocalApiToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

        return "ahl_" + Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}

/// <summary>A case the user has chosen to track. There is no case search in the API,
/// so this local list is the only "my cases" that can exist.</summary>
public sealed class TrackedCase
{
    public required string StorageKey { get; set; }
    public required string Display { get; set; }

    public int? Number { get; set; }
    public int? Month { get; set; }
    public int? Year { get; set; }
    public long? CaseId { get; set; }

    /// <summary>
    /// A user-supplied name. The API exposes no case title, court or parties, so without
    /// this a case list is just a column of numbers.
    /// </summary>
    public string? Nickname { get; set; }

    /// <summary>
    /// Which נט המשפט identity this case is reachable under.
    ///
    /// One card can be several people there, and a case visible to one of them is not in
    /// another's list at all — so "open the case" is only meaningful once it is known who
    /// is asking. Stamped when the case is added from a portal list, which is the moment
    /// the answer is known for certain.
    ///
    /// Null for a case typed in by hand, or added before identities were understood. Those
    /// are collected under whatever identity is currently pinned, which is what happened
    /// for every case before this existed.
    /// </summary>
    public string? PortalIdentity { get; set; }

    /// <summary>Its name, so a list can say whose case this is without asking נט המשפט.</summary>
    public string? PortalIdentityLabel { get; set; }

    /// <summary>
    /// The matter this case belongs to in the CRM, when the lawyer has said which.
    /// </summary>
    /// <remarks>
    /// A cross-link and nothing more. The CRM owns the client, the matter and everything
    /// personal about them; this holds only its integer id, so that a consumer reading this
    /// machine can join a court case to the matter it belongs to without either system
    /// copying the other's data. Null for every case until someone sets it, and an absent
    /// property in an older file deserialises to exactly that.
    /// </remarks>
    public int? CrmCaseId { get; set; }

    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastSyncedAt { get; set; }

    /// <summary>
    /// Why the last attempt to update this case brought nothing back.
    /// </summary>
    /// <remarks>
    /// Null when the last attempt collected something, which is what <see cref="LastSyncedAt"/>
    /// then dates. The two are not the same claim and must not be collapsed: a case both
    /// sources refused has been *attempted*, not updated, and marking it updated puts a
    /// freshness stamp over an empty case file — which is the one thing this application
    /// exists not to do.
    /// </remarks>
    public string? LastSyncProblem { get; set; }

    /// <summary>
    /// Whether the automatic passes may update this case.
    /// </summary>
    /// <remarks>
    /// True by default, and true for every case written before this existed — the absent
    /// property deserialises to the default, and a case that silently stopped updating
    /// after an upgrade would be the worst possible way to introduce this.
    ///
    /// It governs the background sweep and the startup pass only. Opening a case and
    /// asking for it is explicit, and is always obeyed.
    /// </remarks>
    public bool SyncEnabled { get; set; } = true;

    /// <summary>
    /// Marked by the lawyer as a favourite, which puts it at the top of the case list.
    /// </summary>
    /// <remarks>
    /// Display only. It changes nothing about how or when the case is updated — that is
    /// <see cref="SyncEnabled"/>, and the two are kept apart so that pinning a case to the top
    /// never quietly starts or stops traffic to נט המשפט.
    /// </remarks>
    public bool Favorite { get; set; }
}
