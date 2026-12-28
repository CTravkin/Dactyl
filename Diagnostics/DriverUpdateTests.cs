using BioKeyReset.Models;
using BioKeyReset.Services;

namespace BioKeyReset.Diagnostics;

internal static class DriverUpdateTests
{
    private const string Hardware = @"USB\VID_047D&PID_8054";

    internal static void Run(Action<string, bool> test)
    {
        var reader = new BiometricDeviceInfo
        {
            InstanceId = Hardware + @"\A123B", VidPid = "VID_047D&PID_8054",
            HardwareIds = [Hardware + "&REV_0000", Hardware],
            DriverDate = new DateTime(2022, 12, 19), DriverVersion = "6.0.20.1123"
        };
        test("Instance label", reader.InstanceLabel == "A123B" && reader.InstanceId == Hardware + @"\A123B" &&
            new BiometricDeviceInfo { InstanceId = "alternate" }.InstanceLabel == "alternate");
        test("Driver date", reader.DriverLabel == $"6.0.20.1123, {reader.DriverDate:d}");
        test("Driver exact hardware", DriverUpdateService.Matches(reader, Hardware.ToLowerInvariant()) &&
            !DriverUpdateService.Matches(reader, Hardware + "0") && !DriverUpdateService.Matches(reader, "") &&
            !DriverUpdateService.Matches(reader, @"USB\Class_FF"));

        var session = new Session();
        int checks = 0;
        var service = new DriverUpdateService(name => name switch
        {
            "Microsoft.Update.Session" => session,
            "Microsoft.Update.UpdateColl" => new List<Update>(),
            _ => throw new InvalidOperationException()
        }, _ => checks++);
        var offer = service.Search(reader).Offers.Single();
        test("Only matching WUA offer", session.Online && session.Criteria.Contains("Type='Driver'") &&
            offer.Title.EndsWith("6.0.25.1123") && offer.Date?.Year == 2024 && offer.Terms == "terms" &&
            !session.Candidate.EulaAccepted && session.Downloads == 0 && session.Installs == 0);
        bool Blocked(DriverOffer changed)
        {
            try { service.Install(reader, changed); return false; }
            catch (InvalidOperationException) { return session.Installs == 0; }
        }
        test("Driver offer binding", Blocked(offer with { Id = Guid.Empty.ToString() }) &&
            Blocked(offer with { Revision = 2 }) && Blocked(offer with { Terms = "" }) &&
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
            !session.Online && session.Criteria.Contains(offer.Id) && checks == 2);
        test("Separate download and install", phases.SequenceEqual(new[] { "Downloading", "InstallDriver" }));
        const int tlsError = unchecked((int)0x80072F8F);
        session.SearchCode = 3;
        var partial = service.Search(reader);
        test("Partial search preserves matching driver", partial.StatusKey == "PartialOffers" &&
            partial.Offers.Single() == offer && partial.Warning == tlsError);
        try { service.Install(reader, offer); test("Incomplete driver recheck", false); }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            test("Incomplete driver recheck", ex.HResult == tlsError && session.Downloads == 2 && session.Installs == 1);
        }

        session.NoUpdates = true;
        var incomplete = service.Search(reader);
        session.SearchCode = 2;
        var empty = service.Search(reader);
        test("Distinguish partial and complete empty searches", incomplete.StatusKey == "PartialEmpty" &&
            incomplete.Warning == tlsError && empty.StatusKey == "NoOffers" && empty.Warning == null);
        session.SearchCode = 4;
        try { service.Search(reader); test("Failed WUA search", false); }
        catch (System.Runtime.InteropServices.COMException ex) { test("Failed WUA search", ex.HResult == tlsError); }

        bool VerifyRetry(DriverSearchResult first, DriverSearchResult next, bool current, int expected)
        {
            int calls = 0, retries = 0;
            var result = ViewModels.MainViewModel.SearchWithRetryAsync(
                () => Task.FromResult(++calls == 1 ? first : next), () => current, _ => retries++)
                .GetAwaiter().GetResult();
            return calls == expected && retries == expected - 1 && result == (expected == 1 ? first : next);
        }
        test("Retry incomplete empty search once", VerifyRetry(incomplete, empty, true, 2) &&
            VerifyRetry(incomplete, incomplete, true, 2));
        test("No retry for complete search, usable offers or changed reader",
            VerifyRetry(empty, incomplete, true, 1) && VerifyRetry(partial, empty, true, 1) &&
            VerifyRetry(incomplete, empty, false, 1));
    }

    // Simulate the WUA automation interfaces without any live update operation.
    internal sealed class Update
    {
        public string DriverHardwareID { get; init; } = Hardware;
        public string Title => "Reader - Biometric - 6.0.25.1123";
        public DateTime DriverVerDate => new(2024, 11, 25);
        public object Identity => new { UpdateID = "d083d1b6-4e1e-4b57-b20b-4b7d3f202469", RevisionNumber = 1 };
        public object InstallationBehavior => new { CanRequestUserInput = false };
        public bool IsInstalled => false;
        public bool IsHidden { get; init; }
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
        public string Criteria { get; set; } = "";
        public Update Candidate { get; } = new();
        public List<Update> Updates { get; set; } = [];
        public bool NoUpdates, FailDownload;
        public int SearchCode = 2;
        public int Downloads, Installs;
        public bool AllowSourcePrompts { get; set; }
        public bool IsBusy { get; set; }
        public bool RebootRequiredBeforeInstallation => false;
        public Session CreateUpdateSearcher() => this;
        public Session CreateUpdateDownloader() => this;
        public Session CreateUpdateInstaller() => this;
        public object Search(string criteria)
        {
            Criteria = criteria;
            return new
            {
                ResultCode = SearchCode,
                Warnings = new List<object> { new { HResult = unchecked((int)0x80072F8F) } },
                Updates = NoUpdates ? new List<Update>() : new List<Update> { new() { DriverHardwareID = Hardware + "0" },
                    new() { IsHidden = true }, Candidate }
            };
        }

        public Result Download()
        {
            Downloads++;
            Candidate.IsDownloaded = !FailDownload;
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
