using System.Runtime.InteropServices;
using Dactyl.Models;

namespace Dactyl.Services;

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
    public bool AmbiguousTarget { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal string TargetIdsKey { get; init; } = "";
}

internal sealed record DriverSearchResult(DriverOffer[] Offers, bool Partial, int? Warning, bool Retryable = false)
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
    private readonly Func<BiometricDeviceInfo, HashSet<string>> _otherIds;
    private readonly string _maintenanceGate;

    private sealed record Candidate(DriverOffer Offer, object Update, string[] TargetIds);

    internal DriverUpdateService() : this(name =>
        Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!,
        DeviceDiscoveryService.RequireDriverReaderPresent, DeviceDiscoveryService.OtherPresentDeviceIds) { }

    internal DriverUpdateService(Func<string, object> create, Action<BiometricDeviceInfo> check,
        Func<BiometricDeviceInfo, HashSet<string>> otherIds,
        string maintenanceGate = WbioServiceController.MaintenanceGate)
    {
        _create = create;
        _check = check;
        _otherIds = otherIds;
        _maintenanceGate = maintenanceGate;
    }

    internal static string? SearchBlocker(BiometricDeviceInfo device) =>
        device.HardwareIds.Any(id => Matches(device, id)) ? null :
        device.HardwareIds.Any(id => !string.IsNullOrWhiteSpace(id)) ? "NoMatchingId" : "NoHardwareId";

    internal static bool CanSearch(BiometricDeviceInfo device) => SearchBlocker(device) == null;

    // Treat PnP IDs as opaque when matching. A compatible ID alone can describe
    // a whole class of devices, even when WUA publishes it as DriverHardwareID.
    internal static bool Matches(BiometricDeviceInfo device, string? id) =>
        !string.IsNullOrWhiteSpace(id) && !IsGenericId(id) &&
        device.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase) &&
        !device.CompatibleIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    private static bool IsGenericId(string id) =>
        id.StartsWith(@"USB\Class_", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"USB\MS_COMP_", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"PCI\CC_", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith(@"HID\HID_DEVICE", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("*PNP", StringComparison.OrdinalIgnoreCase) ||
        id.Equals(@"USB\COMPOSITE", StringComparison.OrdinalIgnoreCase) ||
        id.Equals(@"ROOT\SYSTEM", StringComparison.OrdinalIgnoreCase) ||
        id.Equals(@"ROOT\USB", StringComparison.OrdinalIgnoreCase);

    private object Session()
    {
        dynamic session = _create("Microsoft.Update.Session");
        session.ClientApplicationID = "Dactyl";
        return session;
    }

    private static (List<Candidate> Items, bool Partial, int? Warning, bool Retryable) Candidates(
        object sessionObject, BiometricDeviceInfo device, DriverOffer? selected = null)
    {
        dynamic session = sessionObject;
        dynamic searcher = session.CreateUpdateSearcher();
        // Use the configured Windows update source. Recheck the exact revision
        // against the local applicability data before installing a selected offer.
        searcher.Online = selected == null;
        searcher.CanAutomaticallyUpgradeService = false;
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
                throw new COMException(T("SearchFailed"), warning.Value);
            throw new InvalidOperationException(T("SearchFailed"));
        }
        var items = new List<Candidate>();
        bool partial = code == SucceededWithErrors;
        dynamic updates = result.Updates;
        for (int i = 0; i < (int)updates.Count; ++i)
        {
            try { AddCandidate((object)updates[i]); }
            catch (Exception ex) when (selected == null && ex is COMException or InvalidCastException
                or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // A broken catalog entry cannot invalidate unrelated offers.
                // The exact pre-install check deliberately propagates errors.
                partial = true;
                warning ??= ex.HResult;
            }
        }
        return (items, partial, warning, code == SucceededWithErrors);

        void AddCandidate(object value)
        {
            dynamic update = value;
            if ((int)update.Type != 2 || (bool)update.IsInstalled || (bool)update.IsHidden) return;
            dynamic identity = update.Identity;
            if (!Guid.TryParse((string?)identity.UpdateID, out var updateId) || (int)identity.RevisionNumber <= 0)
            {
                partial = true;
                return;
            }
            int revision = identity.RevisionNumber;
            if (selected != null && (updateId != Guid.Parse(selected.Id) || revision != selected.Revision)) return;

            string[] ids = GetTargetIds((object)update);
            string? match = ids.FirstOrDefault(id => Matches(device, id));
            bool hasApplicableIds = ids.Length > 0 && ids.All(id => Matches(device, id));
            if (!hasApplicableIds || (int)update.BundledUpdates.Count != 0)
            {
                if (match != null || ids.Length == 0 || ids.Any(id => IsReportedId(device, id))) partial = true;
                return;
            }

            bool needsTerms = !update.EulaAccepted;
            string terms = "";
            if (needsTerms || selected is { Terms.Length: > 0 })
            {
                try { terms = (string?)update.EulaText ?? ""; }
                catch (COMException) { }
            }
            DateTime? date;
            try { date = (DateTime?)update.DriverVerDate; }
            catch (COMException) { date = null; }
            var offer = new DriverOffer(updateId.ToString("D"), revision,
                match!.ToUpperInvariant(), (string)update.Title, date, terms,
                (bool)update.InstallationBehavior.CanRequestUserInput)
            {
                MissingTerms = needsTerms && string.IsNullOrWhiteSpace(terms),
                TargetIdsKey = string.Join('\0', ids.Select(id => id.ToUpperInvariant()).Order(StringComparer.Ordinal))
            };
            items.Add(new(offer, (object)update, ids));
        }
    }

    private static bool IsReportedId(BiometricDeviceInfo device, string id) =>
        device.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase) ||
        device.CompatibleIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    private static string[] GetTargetIds(object value)
    {
        dynamic update = value;
        dynamic entries = update.WindowsDriverUpdateEntries;
        int count = entries.Count;
        if (count == 0) return [];

        // Check every applicable entry. The singular property alone cannot
        // establish the scope of a multi-entry package.
        var ids = new List<string>(count + 1);
        for (int i = 0; i < count; i++)
            ids.Add((string?)entries[i].DriverHardwareID ?? string.Empty);
        if (update.DriverHardwareID is string { Length: > 0 } summary) ids.Add(summary);
        return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal DriverSearchResult Search(BiometricDeviceInfo device)
    {
        if (SearchBlocker(device) is string reason) throw new InvalidOperationException(T(reason));
        _check(device);
        var result = Candidates(Session(), device);
        var groups = result.Items.GroupBy(c => (c.Offer.Id, c.Offer.Revision)).ToArray();
        var usable = groups.Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
        var otherIds = usable.Length == 0 ? null : _otherIds(device);
        _check(device);
        return new(usable.Select(c => c.Offer with { AmbiguousTarget = c.TargetIds.Any(otherIds!.Contains) }).ToArray(),
            result.Partial || usable.Length != groups.Length, result.Warning, result.Retryable);
    }

    // The caller has already shown the exact title, date, device and any terms.
    internal bool Install(BiometricDeviceInfo device, DriverOffer selected, Action<string>? progress = null)
    {
        _check(device);
        if (selected.MissingTerms) throw new InvalidOperationException(T("TermsMissing"));
        if (selected.AmbiguousTarget) throw new InvalidOperationException(T("AmbiguousTarget"));
        if (selected.Interactive || !Matches(device, selected.HardwareId) ||
            !Guid.TryParse(selected.Id, out _) || selected.Revision <= 0)
            throw new InvalidOperationException(T("OfferChanged"));
        object sessionObject = Session();
        dynamic session = sessionObject;
        var candidate = RequireOffer(sessionObject, device, selected);
        dynamic update = candidate.Update;
        dynamic installer = session.CreateUpdateInstaller();
        RequireInstallerReady((object)installer);
        RequireUniqueTarget(device, candidate);
        if (!update.EulaAccepted)
        {
            if (selected.Terms.Length == 0) throw new InvalidOperationException(T("TermsMissing"));
            update.AcceptEula();
        }
        if (!update.IsDownloaded)
        {
            progress?.Invoke("Downloading");
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = SingleUpdate(candidate.Update);
            RequireSuccess((object)downloader.Download(), "DownloadFailed");
            if (!update.IsDownloaded) throw new InvalidOperationException(T("DownloadFailed"));
        }

        return WbioServiceController.Exclusive(() =>
        {
            progress?.Invoke("InstallDriver");
            candidate = RequireOffer(sessionObject, device, selected);
            update = candidate.Update;
            if (!update.EulaAccepted) throw new InvalidOperationException(T("TermsMissing"));
            if (!update.IsDownloaded) throw new InvalidOperationException(T("DownloadFailed"));
            installer.Updates = SingleUpdate(candidate.Update);
            installer.AllowSourcePrompts = false;
            RequireInstallerReady((object)installer);
            RequireUniqueTarget(device, candidate);
            dynamic result = installer.Install();
            RequireSuccess((object)result, "InstallFailed");
            return (bool)result.RebootRequired;
        }, _maintenanceGate);
    }

    private static Candidate RequireOffer(object session, BiometricDeviceInfo device, DriverOffer selected)
    {
        var result = Candidates(session, device, selected);
        if (result.Items.Count == 1 && result.Items[0].Offer.MissingTerms)
            throw new InvalidOperationException(T("TermsMissing"));
        if (result.Partial || result.Items.Count != 1 || result.Items[0].Offer != selected)
            throw new InvalidOperationException(T("OfferChanged"));
        return result.Items[0];
    }

    private void RequireUniqueTarget(BiometricDeviceInfo device, Candidate candidate)
    {
        var otherIds = _otherIds(device);
        _check(device);
        if (candidate.TargetIds.Any(otherIds.Contains)) throw new InvalidOperationException(T("AmbiguousTarget"));
    }

    private dynamic SingleUpdate(object update)
    {
        dynamic collection = _create("Microsoft.Update.UpdateColl");
        collection.Add((dynamic)update);
        return collection;
    }

    private static void RequireInstallerReady(object installerObject)
    {
        dynamic installer = installerObject;
        if (installer.IsBusy || installer.RebootRequiredBeforeInstallation)
            throw new InvalidOperationException(T("InstallerBusy"));
    }

    private static void RequireSuccess(object value, string key)
    {
        dynamic result = value;
        dynamic item = result.GetUpdateResult(0);
        if ((int)result.ResultCode != Succeeded || (int)item.ResultCode != Succeeded || (int)item.HResult < 0)
            throw new InvalidOperationException($"{T(key)} (0x{(int)item.HResult:X8})");
    }
}
