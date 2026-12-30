using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Dactyl.Models;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class DriverUpdateTests
{
    private const string Hardware = @"USB\VID_047D&PID_8054";
    private const string Alternate = Hardware + "&REV_0000";
    private const string Compatible = @"USB\Class_FF";
    private const string Foreign = @"USB\VID_1234&PID_5678";
    private const int TlsError = unchecked((int)0x80072F8F);

    internal static void Run(Action<string, bool> test)
    {
        var reader = new BiometricDeviceInfo
        {
            InstanceId = Hardware + @"\A123B", VidPid = "VID_047D&PID_8054",
            HardwareIds = [Alternate, Hardware], CompatibleIds = [Compatible],
            DriverDate = new DateTime(2022, 12, 19), DriverVersion = "6.0.20.1123"
        };
        test("Instance label", reader.InstanceLabel == "A123B" && reader.InstanceId == Hardware + @"\A123B" &&
            new BiometricDeviceInfo { InstanceId = "alternate" }.InstanceLabel == "alternate");
        test("Driver date", reader.DriverLabel == $"6.0.20.1123, {reader.DriverDate:d}");
        test("Driver exact hardware", DriverUpdateService.Matches(reader, Hardware.ToLowerInvariant()) &&
            !DriverUpdateService.Matches(reader, Hardware + "0") && !DriverUpdateService.Matches(reader, "") &&
            !DriverUpdateService.Matches(reader, Compatible));
        test("Generic or compatible-only IDs cannot enable driver search", DriverUpdateService.CanSearch(reader) &&
            !DriverUpdateService.CanSearch(new() { HardwareIds = [Compatible] }) &&
            !DriverUpdateService.CanSearch(new() { CompatibleIds = [Hardware] }) &&
            !DriverUpdateService.CanSearch(new() { HardwareIds = [Hardware], CompatibleIds = [Hardware] }));
        VerifyDiscovery(test, reader);

        var session = new Session();
        int checks = 0;
        var service = CreateService(session, _ => checks++);
        var offer = service.Search(reader).Offers.Single();
        test("Only matching WUA offer", session.Online && session.Criteria.Contains("Type='Driver'") &&
            offer.Title.EndsWith("6.0.25.1123") && offer.Date?.Year == 2024 && offer.Terms == "terms" &&
            !session.CanAutomaticallyUpgradeService && !session.Candidate.EulaAccepted &&
            session.Downloads == 0 && session.Installs == 0);
        bool Blocked(DriverOffer changed)
        {
            try { service.Install(reader, changed); return false; }
            catch (InvalidOperationException) { return session.Installs == 0; }
        }
        test("Driver offer binding", Blocked(offer with { Id = Guid.Empty.ToString() }) &&
            Blocked(offer with { Id = "malformed" }) && Blocked(offer with { Revision = 2 }) && Blocked(offer with { Terms = "" }) &&
            Blocked(offer with { Interactive = true }) && Blocked(offer with { Title = "changed" }));
        test("Date optional and publisher title retained", (offer with { Date = null }).Label == "6.0.25.1123" &&
            (offer with { Title = "Fingerprint reader", Date = null }).Label == "Fingerprint reader");
        session.Candidate.EulaText = "";
        var missingTerms = service.Search(reader).Offers.Single();
        test("Missing terms visible but not accepted", missingTerms.MissingTerms && Blocked(missingTerms) &&
            session.Downloads == 0 && !session.Candidate.EulaAccepted);
        session.Candidate.EulaText = "terms";
        session.IsBusy = true;
        test("Driver installer busy", Blocked(offer) && session.Downloads == 0);
        session.IsBusy = false;
        session.FailDownload = true;
        test("No install after failed download", Blocked(offer) && session.Downloads == 1);
        session.FailDownload = false;
        offer = service.Search(reader).Offers.Single();
        checks = 0;
        var phases = new List<string>();
        test("Selected driver only", service.Install(reader, offer, phases.Add) && session.Downloads == 2 &&
            session.Installs == 1 && session.Updates.Single() == session.Candidate && session.Candidate.EulaAccepted &&
            !session.Online && session.Criteria.Contains(offer.Id) && checks == 3);
        test("Separate download and install", phases.SequenceEqual(new[] { "Downloading", "InstallDriver" }));
        session.SearchCode = 3;
        var partial = service.Search(reader);
        test("Partial search preserves matching driver", partial.StatusKey == "PartialOffers" &&
            partial.Offers.Single() == offer && partial.Warning == TlsError);
        try { service.Install(reader, offer); test("Incomplete driver recheck", false); }
        catch (COMException ex)
        {
            test("Incomplete driver recheck", ex.HResult == TlsError && session.Downloads == 2 && session.Installs == 1);
        }

        session.NoUpdates = true;
        var incomplete = service.Search(reader);
        session.SearchCode = 2;
        var empty = service.Search(reader);
        test("Distinguish partial and complete empty searches", incomplete.StatusKey == "PartialEmpty" &&
            incomplete.Warning == TlsError && incomplete.Retryable && empty.StatusKey == "NoOffers" && empty.Warning == null);
        session.SearchCode = 4;
        try { service.Search(reader); test("Failed WUA search", false); }
        catch (COMException ex) { test("Failed WUA search", ex.HResult == TlsError); }

        bool VerifyRetry(DriverSearchResult first, DriverSearchResult next, bool current, int expected)
        {
            int calls = 0, retries = 0;
            var result = MainViewModel.SearchWithRetryAsync(
                () => Task.FromResult(++calls == 1 ? first : next), () => current, _ => retries++)
                .GetAwaiter().GetResult();
            return calls == expected && retries == expected - 1 && result == (expected == 1 ? first : next);
        }
        test("Retry incomplete empty search once", VerifyRetry(incomplete, empty, true, 2) &&
            VerifyRetry(incomplete, incomplete, true, 2));
        test("No retry for complete search, usable offers or changed reader",
            VerifyRetry(empty, incomplete, true, 1) && VerifyRetry(partial, empty, true, 1) &&
            VerifyRetry(incomplete, empty, false, 1) && VerifyRetry(incomplete with { Retryable = false }, empty, true, 1));
        test("Reader reference and refresh generation both define a current search",
            MainViewModel.IsCurrentDriverSearch(reader, reader, 1, 1) &&
            !MainViewModel.IsCurrentDriverSearch(reader, reader, 1, 2) &&
            !MainViewModel.IsCurrentDriverSearch(reader, new BiometricDeviceInfo { InstanceId = reader.InstanceId }, 1, 1));
        bool stillCurrent = true;
        int searches = 0;
        var superseded = MainViewModel.SearchWithRetryAsync(() => { searches++; return Task.FromResult(incomplete); },
            () => stillCurrent, _ => stillCurrent = false).GetAwaiter().GetResult();
        test("Refresh during retry notification suppresses the second search", superseded == incomplete && searches == 1);

        VerifyApplicability(test, reader);
        VerifyRevalidation(test, reader);
    }

    private static void VerifyDiscovery(Action<string, bool> test, BiometricDeviceInfo reader)
    {
        DeviceDiscoveryService.RequireEnumerationEnd("SetupDiEnumDeviceInterfaces", 259);
        try
        {
            DeviceDiscoveryService.RequireEnumerationEnd("SetupDiEnumDeviceInterfaces", 5);
            test("PnP enumeration errors are not an empty or truncated result", false);
        }
        catch (Win32Exception ex) { test("PnP enumeration errors are not an empty or truncated result", ex.NativeErrorCode == 5); }

        static string[] Parse(string value) => DeviceDiscoveryService.ParseDeviceIds(Encoding.Unicode.GetBytes(value));
        static bool Invalid(byte[] value)
        {
            try { DeviceDiscoveryService.ParseDeviceIds(value); return false; }
            catch (Win32Exception ex) { return ex.NativeErrorCode == 13; }
        }
        test("PnP parses exact Unicode multi-string entries", Parse($"{Hardware}\0{Compatible}\0\0").SequenceEqual([Hardware, Compatible]) &&
            Parse("\0").Length == 0);
        test("Optional display metadata fails independently",
            DeviceDiscoveryService.OptionalProperty(() => throw new Win32Exception(5), "") == "" &&
            DeviceDiscoveryService.OptionalProperty(() => throw new DecoderFallbackException(), "unknown") == "unknown" &&
            DeviceDiscoveryService.OptionalProperty(() => "valid", "") == "valid");
        test("PnP rejects malformed multi-string IDs", Invalid(Encoding.Unicode.GetBytes(Hardware + "\0")) &&
            Invalid(Encoding.Unicode.GetBytes(Hardware + "\0\0" + Compatible + "\0\0")) && Invalid([65]) &&
            Invalid([0x00, 0xD8, 0x00, 0x00, 0x00, 0x00]));
        test("VID and PID cannot come from the serial component", DeviceDiscoveryService.GetVidPid(reader.InstanceId) == reader.VidPid &&
            DeviceDiscoveryService.GetVidPid(@"USB\Unknown\VID_047D&PID_8054") == "—");
        test("PnP compares IDs without order or casing assumptions", DeviceDiscoveryService.SameDriverIds(reader, new()
        {
            HardwareIds = [Hardware.ToLowerInvariant(), Alternate], CompatibleIds = [Compatible.ToLowerInvariant()], DriverDate = reader.DriverDate
        }) && !DeviceDiscoveryService.SameDriverIds(reader, new()
        {
            HardwareIds = [Hardware, Alternate], CompatibleIds = [], DriverDate = reader.DriverDate
        }));
    }

    private static void VerifyApplicability(Action<string, bool> test, BiometricDeviceInfo reader)
    {
        var session = new Session();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var service = CreateService(session, otherIds: _ => seen);
        session.ReturnedUpdates = [new() { BrokenEntries = true }, session.Candidate];
        var recovered = service.Search(reader);
        test("Unreadable driver entry yields a partial search and preserves other offers",
            recovered is { StatusKey: "PartialOffers", Offers.Length: 1, Warning: TlsError });
        session.ReturnedUpdates = [new() { BrokenEntries = true }];
        bool rejected = false;
        try { service.Install(reader, recovered.Offers.Single()); }
        catch (COMException ex) { rejected = ex.HResult == TlsError; }
        test("Unreadable exact offer stops before terms and download", rejected &&
            !session.Candidate.EulaAccepted && session.Downloads == 0 && session.Installs == 0);
        session.ReturnedUpdates = [new() { DriverHardwareID = Compatible }];
        test("Generic match does not become an installable offer or complete absence",
            service.Search(reader) is { StatusKey: "PartialEmpty", Retryable: false });
        session.ReturnedUpdates = [new() { DriverHardwareID = Foreign }];
        test("Foreign driver does not match selected device", service.Search(reader).StatusKey == "NoOffers");
        session.ReturnedUpdates = [new() { TargetIds = [Hardware, Foreign] }];
        test("A mixed package cannot pass on a matching summary alone", service.Search(reader).StatusKey == "PartialEmpty");
        session.ReturnedUpdates = [new() { TargetIds = [Hardware, Compatible] }];
        test("A mixed package cannot authorize a generic entry", service.Search(reader).StatusKey == "PartialEmpty");
        session.ReturnedUpdates = [new() { TargetIds = [] }];
        test("A summary without applicable entries is insufficient", service.Search(reader).StatusKey == "PartialEmpty");
        session.ReturnedUpdates = [new() { BundledUpdates = [new() { DriverHardwareID = Foreign }] }];
        test("A bundle cannot authorize an unexamined companion", service.Search(reader).StatusKey == "PartialEmpty");
        session.ReturnedUpdates = [session.Candidate, session.Candidate];
        test("Duplicate update identity is not offered", service.Search(reader).StatusKey == "PartialEmpty");

        session.Candidate.TargetIds = [Hardware, Alternate];
        session.ReturnedUpdates = [session.Candidate];
        var exact = service.Search(reader).Offers.Single();
        session.Candidate.TargetIds = [Hardware];
        test("Changing other applicable IDs invalidates confirmed offer", Rejects(service, reader, exact, "OfferChanged") &&
            !session.Candidate.EulaAccepted && session.Downloads == 0 && session.Installs == 0);
        session.Candidate.TargetIds = [Hardware, Alternate];
        seen.Add(Alternate.ToLowerInvariant());
        var ambiguous = service.Search(reader).Offers.Single();
        test("A second present device matching any package ID blocks install", ambiguous.AmbiguousTarget &&
            Rejects(service, reader, ambiguous, "AmbiguousTarget") && Rejects(service, reader, exact, "AmbiguousTarget") &&
            !session.Candidate.EulaAccepted && session.Downloads == 0 && session.Installs == 0);
    }

    private static void VerifyRevalidation(Action<string, bool> test, BiometricDeviceInfo reader)
    {
        var session = new Session();
        bool present = true;
        bool otherReader = false;
        var service = CreateService(session, _ =>
        {
            if (!present) throw new InvalidOperationException(T("ReaderChanged"));
        }, _ => otherReader ? new(StringComparer.OrdinalIgnoreCase) { Hardware } : new(StringComparer.OrdinalIgnoreCase));
        var confirmed = service.Search(reader).Offers.Single();

        session.DuringSearch = () => present = false;
        test("Reader removed during exact recheck stops before EULA and download", Rejects(service, reader, confirmed, "ReaderChanged") &&
            !session.Candidate.EulaAccepted && session.Downloads == 0 && session.Installs == 0);
        present = true;
        try { service.Search(reader); test("Removed reader cannot publish search results", false); }
        catch (InvalidOperationException ex) { test("Removed reader cannot publish search results", ex.Message == T("ReaderChanged")); }
        present = true;
        session.DuringSearch = null;

        session.AfterDownload = () => session.Candidate.IsHidden = true;
        test("Withdrawal after download prevents install", Rejects(service, reader, confirmed, "OfferChanged") &&
            session.Candidate.EulaAccepted && session.Downloads == 1 && session.Installs == 0);
        session.Candidate.IsHidden = false;
        session.Candidate.IsDownloaded = false;
        confirmed = service.Search(reader).Offers.Single();
        session.AfterDownload = () => otherReader = true;
        test("Matching device connected during download prevents install", Rejects(service, reader, confirmed, "AmbiguousTarget") &&
            session.Downloads == 2 && session.Installs == 0);

        otherReader = false;
        session.Candidate.IsDownloaded = false;
        session.AfterDownload = () => session.IsBusy = true;
        test("Installer becoming busy during download prevents install", Rejects(service, reader, confirmed, "InstallerBusy") &&
            session.Downloads == 3 && session.Installs == 0);
        session.IsBusy = false;
        session.Candidate.IsDownloaded = false;
        session.AfterDownload = () => present = false;
        test("Reader removed during download prevents install", Rejects(service, reader, confirmed, "ReaderChanged") &&
            session.Downloads == 4 && session.Installs == 0);

        var fresh = new Session();
        var freshService = CreateService(fresh);
        var withTerms = freshService.Search(reader).Offers.Single();
        test("Accepted terms remain bound through successful download and exact recheck",
            freshService.Install(reader, withTerms) && fresh.Candidate.EulaAccepted && fresh.Searches == 3 &&
            fresh.Downloads == 1 && fresh.Installs == 1);
        var conflict = new Session();
        string gate = $"Local\\Dactyl.Test.{Guid.NewGuid():N}";
        var guarded = CreateService(conflict, gate: gate);
        var matching = guarded.Search(reader).Offers.Single();
        bool denied = WbioServiceController.Exclusive(() => Task.Run(() =>
            Rejects(guarded, reader, matching, "MaintenanceBusy")).GetAwaiter().GetResult(), gate);
        test("A concurrent maintenance operation prevents the final driver install",
            denied && conflict.Installs == 0);
    }

    private static bool Rejects(DriverUpdateService service, BiometricDeviceInfo reader, DriverOffer offer, string reason)
    {
        try { service.Install(reader, offer); return false; }
        catch (InvalidOperationException ex) { return ex.Message == T(reason); }
    }

    private static DriverUpdateService CreateService(Session session, Action<BiometricDeviceInfo>? check = null,
        Func<BiometricDeviceInfo, HashSet<string>>? otherIds = null, string? gate = null) => new(name => name switch
    {
        "Microsoft.Update.Session" => session,
        "Microsoft.Update.UpdateColl" => new List<Update>(),
        _ => throw new InvalidOperationException()
    }, check ?? (_ => { }), otherIds ?? (_ => new(StringComparer.OrdinalIgnoreCase)),
        gate ?? $"Local\\Dactyl.Test.{Guid.NewGuid():N}");

    // Simulate the WUA automation interfaces without any live update operation.
    internal sealed record Entry(string DriverHardwareID);

    internal sealed class Update
    {
        public string DriverHardwareID { get; init; } = Hardware;
        public string[]? TargetIds { get; set; }
        public bool BrokenEntries { get; init; }
        public List<Entry> WindowsDriverUpdateEntries => BrokenEntries ? throw new COMException("read", TlsError) :
            (TargetIds ?? [DriverHardwareID]).Select(id => new Entry(id)).ToList();
        public List<Update> BundledUpdates { get; init; } = [];
        public string Title => "Reader - Biometric - 6.0.25.1123";
        public DateTime DriverVerDate => new(2024, 11, 25);
        public object Identity => new { UpdateID = "d083d1b6-4e1e-4b57-b20b-4b7d3f202469", RevisionNumber = 1 };
        public object InstallationBehavior => new { CanRequestUserInput = false };
        public bool IsInstalled => false;
        public bool IsHidden { get; set; }
        public int Type => 2;
        public bool IsDownloaded { get; set; }
        public bool EulaAccepted { get; private set; }
        public string EulaText { get; set; } = "terms";
        public void AcceptEula() => EulaAccepted = true;
    }

    internal sealed class Session
    {
        public string ClientApplicationID { get; set; } = "";
        public bool Online { get; set; }
        public bool CanAutomaticallyUpgradeService { get; set; } = true;
        public string Criteria { get; set; } = "";
        public Update Candidate { get; } = new();
        public List<Update> Updates { get; set; } = [];
        public List<Update>? ReturnedUpdates { get; set; }
        public Action? DuringSearch { get; set; }
        public Action? AfterDownload { get; set; }
        public bool NoUpdates, FailDownload;
        public int SearchCode = 2;
        public int Searches, Downloads, Installs;
        public bool AllowSourcePrompts { get; set; }
        public bool IsBusy { get; set; }
        public bool RebootRequiredBeforeInstallation => false;
        public Session CreateUpdateSearcher() => this;
        public Session CreateUpdateDownloader() => this;
        public Session CreateUpdateInstaller() => this;
        public object Search(string criteria)
        {
            Searches++;
            Criteria = criteria;
            DuringSearch?.Invoke();
            return new
            {
                ResultCode = SearchCode,
                Warnings = new List<object> { new { HResult = TlsError } },
                Updates = NoUpdates ? new List<Update>() : ReturnedUpdates ?? new List<Update> { new() { DriverHardwareID = Hardware + "0" },
                    new() { IsHidden = true }, Candidate }
            };
        }

        public Result Download()
        {
            Downloads++;
            Updates.Single().IsDownloaded = !FailDownload;
            AfterDownload?.Invoke();
            return new Result(FailDownload);
        }

        public Result Install()
        {
            Installs++;
            return new Result(false);
        }
    }

    internal sealed class Result(bool failed)
    {
        public bool RebootRequired => true;
        public int ResultCode => failed ? 4 : 2;
        public int HResult => failed ? -1 : 0;
        public Result GetUpdateResult(int index) => index == 0 ? this : throw new ArgumentOutOfRangeException();
    }
}
