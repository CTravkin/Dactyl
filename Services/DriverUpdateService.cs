using BioKeyReset.Models;

namespace BioKeyReset.Services;

// WUA exposes the driver date separately. Keep the original title, which normally
// includes the version, instead of deriving a version from the date or sorting it.
public sealed record DriverOffer(string Id, int Revision, string HardwareId, string Title,
    DateTime? Date, string Terms, bool Interactive)
{
    public string Description => Date is { } date ? $"{Title} · {date:d}" : Title;
    public string? Version => System.Text.RegularExpressions.Regex.Match(Title,
        @"(?<![\d.])\d+\.\d+\.\d+\.\d+(?![\d.])$") is { Success: true } match ? match.Value : null;
    public string Label => Version == null ? Description : Date is { } date ? $"{Version}, {date:d}" : Version;
    public bool MissingTerms { get; init; }
}

internal sealed record DriverSearchResult(DriverOffer[] Offers, bool Partial, int? Warning)
{
    public string StatusKey => (Partial, Offers.Length == 0) switch
    {
        (true, true) => "PartialEmpty",
        (true, false) => "PartialOffers",
        (false, true) => "NoOffers",
        _ => "Offered"
    };
}

internal sealed class DriverUpdateService
{
    private const string Criteria = "IsInstalled=0 and IsHidden=0 and Type='Driver'";
    private const int Succeeded = 2, SucceededWithErrors = 3;
    private readonly Func<string, object> _create;
    private readonly Action<BiometricDeviceInfo> _check;

    internal DriverUpdateService() : this(name =>
        Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!,
        DeviceDiscoveryService.RequirePresent) { }

    internal DriverUpdateService(Func<string, object> create, Action<BiometricDeviceInfo> check)
    {
        _create = create;
        _check = check;
    }

    internal static bool Matches(BiometricDeviceInfo device, string? id) =>
        !string.IsNullOrWhiteSpace(id) && device.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    private object Session()
    {
        dynamic session = _create("Microsoft.Update.Session");
        session.ClientApplicationID = "BioKey Reset";
        return session;
    }

    private static (List<(DriverOffer offer, object update)> items, bool partial, int? warning) Candidates(
        object sessionObject, BiometricDeviceInfo device, DriverOffer? selected = null)
    {
        dynamic session = sessionObject;
        dynamic searcher = session.CreateUpdateSearcher();
        // Use the configured Windows update source. Recheck the exact revision
        // against the local applicability data before installing a selected offer.
        searcher.Online = selected == null;
        var criteria = Criteria;
        if (selected != null)
            criteria += $" and UpdateID='{Guid.Parse(selected.Id):D}' and RevisionNumber={selected.Revision}";
        dynamic result = searcher.Search(criteria);
        int code = result.ResultCode;
        int? warning = code != Succeeded && (int)result.Warnings.Count > 0
            ? (int)result.Warnings[0].HResult : null;
        // A federated online search can return usable results from one catalog
        // while another is unavailable. Revalidation for installation must be complete.
        if (code != Succeeded && (code != SucceededWithErrors || selected != null))
        {
            if (warning.HasValue)
                throw new System.Runtime.InteropServices.COMException(T("SearchFailed"), warning.Value);
            throw new InvalidOperationException(T("SearchFailed"));
        }
        var items = new List<(DriverOffer, object)>();
        dynamic updates = result.Updates;
        for (int i = 0; i < (int)updates.Count; ++i)
        {
            dynamic update = updates[i];
            if ((int)update.Type != 2 || (bool)update.IsInstalled || (bool)update.IsHidden) continue;
            string? id = update.DriverHardwareID;
            if (!Matches(device, id)) continue;
            dynamic identity = update.Identity;
            bool needsTerms = !update.EulaAccepted;
            string terms = "";
            if (needsTerms)
            {
                try { terms = (string?)update.EulaText ?? ""; }
                catch (System.Runtime.InteropServices.COMException) { }
            }
            DateTime? date;
            try { date = (DateTime?)update.DriverVerDate; }
            catch (System.Runtime.InteropServices.COMException) { date = null; }
            var offer = new DriverOffer((string)identity.UpdateID, (int)identity.RevisionNumber,
                id!, (string)update.Title, date, terms,
                (bool)update.InstallationBehavior.CanRequestUserInput)
                { MissingTerms = needsTerms && string.IsNullOrWhiteSpace(terms) };
            items.Add((offer, (object)update));
        }
        return (items, code == SucceededWithErrors, warning);
    }

    internal DriverSearchResult Search(BiometricDeviceInfo device)
    {
        _check(device);
        var result = Candidates(Session(), device);
        _check(device);
        return new(result.items.Select(c => c.offer).ToArray(), result.partial, result.warning);
    }

    // The caller has already shown the exact title, date, device and any terms.
    internal bool Install(BiometricDeviceInfo device, DriverOffer selected, Action<string>? progress = null)
    {
        _check(device);
        if (selected.MissingTerms) throw new InvalidOperationException(T("TermsMissing"));
        if (selected.Interactive || !Matches(device, selected.HardwareId))
            throw new InvalidOperationException(T("OfferChanged"));
        object sessionObject = Session();
        var available = Candidates(sessionObject, device, selected).items;
        if (available.Any(c => c.offer.MissingTerms)) throw new InvalidOperationException(T("TermsMissing"));
        var candidates = available.Where(c => c.offer == selected).ToArray();
        if (candidates.Length != 1) throw new InvalidOperationException(T("OfferChanged"));
        dynamic session = sessionObject;
        dynamic update = candidates[0].update;
        dynamic installer = session.CreateUpdateInstaller();
        if (installer.IsBusy || installer.RebootRequiredBeforeInstallation)
            throw new InvalidOperationException(T("InstallerBusy"));
        if (selected.Terms.Length > 0) update.AcceptEula();
        dynamic collection = _create("Microsoft.Update.UpdateColl");
        collection.Add(update);
        if (!update.IsDownloaded)
        {
            progress?.Invoke("Downloading");
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = collection;
            RequireSuccess((object)downloader.Download(), "DownloadFailed");
            if (!update.IsDownloaded) throw new InvalidOperationException(T("DownloadFailed"));
        }

        _check(device);
        installer.Updates = collection;
        installer.AllowSourcePrompts = false;
        progress?.Invoke("InstallDriver");
        dynamic result = installer.Install();
        RequireSuccess((object)result, "InstallFailed");
        return (bool)result.RebootRequired;
    }

    private static void RequireSuccess(object value, string key)
    {
        dynamic result = value;
        dynamic item = result.GetUpdateResult(0);
        if ((int)result.ResultCode != Succeeded || (int)item.ResultCode != Succeeded || (int)item.HResult < 0)
            throw new InvalidOperationException($"{T(key)} (0x{(int)item.HResult:X8})");
    }
}
