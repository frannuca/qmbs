using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Qmbs.Data;
using Qmbs.Data.Storage;
using Qmbs.Desk;
using Qmbs.Requests;
using Qmbs.Kernels;
using Qmbs.Web.Services;

namespace Qmbs.Web.Components.Pages;

public partial class Pools
{
    private List<PoolSnapshot> Rows = [];
    private List<PoolSnapshot> Latest => Rows.DistinctBy(s => s.Pool.Id, StringComparer.OrdinalIgnoreCase).ToList();
    private IEnumerable<PoolSnapshot> History => Rows.Where(s => s.Pool.Id == Selected?.Pool.Id);
    private IEnumerable<PoolSnapshot> Filtered => Latest.Where(s =>
        $"{s.Pool.Id} {s.Definition.Cusip} {Product(s)} {s.Definition.Vintage} {s.Pool.NetCoupon * 100:0.###} {s.Definition.Agency}"
            .Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase));
    private PoolSnapshot? Selected, Pending;
    private PoolDefinition? Draft;
    private LoanCohort[]? ManualGroups;
    private string Search = "";
    private string CataloguePath = "";
    private readonly HashSet<string> CheckedPools = new(StringComparer.OrdinalIgnoreCase);
    private List<PoolSnapshot>? Removal;
    private bool SingleRemoval;
    private void ReviewPool(PoolSnapshot pool)
    {
        ClearRemoval();
        SingleRemoval = true;
        Removal = [Latest.Single(s => s.Pool.Id.Equals(pool.Pool.Id, StringComparison.OrdinalIgnoreCase))];
    }
    private void ClearRemoval()
    {
        SingleRemoval = false;
        CheckedPools.Clear();
        Removal = null;
    }
    private void CheckPool(string id, ChangeEventArgs e)
    {
        if (e.Value is true) CheckedPools.Add(id);
        else CheckedPools.Remove(id);
    }
    private void CheckAll(ChangeEventArgs e)
    {
        ClearRemoval();
        if (e.Value is true) CheckedPools.UnionWith(Filtered.Select(row => row.Pool.Id));
    }
    private async Task RemoveSelected()
    {
        if (Removal is not { Count: > 0 } rows) return;
        Confirmation = null;
        try
        {
            if (CataloguePath != Ws.DatabasePath) throw new InvalidOperationException("Database changed. Reload the catalogue.");
            using (var db = LoanDatabase.Open(CataloguePath))
                db.RemovePools(rows.Select(r => (r.Pool.Id, r.Revision)));
            await Reload();
            if (Error == null) Confirmation = $"Removed {rows.Count} pool(s) and all their revisions.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; ClearRemoval(); }
    }
    private string? Error, Confirmation;
    private string EffectiveId => Draft!.ResolveId(Latest.Select(s => s.Pool.Id));
    private bool PreviewMatches => Pending is not null && Draft is not null &&
        Pending.Definition == (Draft with { Id = EffectiveId });
    [SupplyParameterFromQuery(Name = "copy")] public bool Copy { get; set; }
    [SupplyParameterFromQuery(Name = "dynamic")] public bool DynamicSetup { get; set; }
    private int Previous;
    private bool Busy;
    private DateOnly Valuation;


    private static string Source(PoolSnapshot s) => (s.Definition.FromLoans ? "Loan proxy" : "Manual")
        + (s.Pool.Cohorts != null ? " · Dynamic WAC" : "");
    private static string Product(PoolSnapshot s) =>
        $"{s.Definition.Program} {Fmt.Months(s.Definition.Term)} · {(s.Definition.Structure == "strips" ? "IO / PO" : "Pass-through")}";
    private static string Download(PoolSnapshot s) =>
        "data:application/json;charset=utf-8," + Uri.EscapeDataString(JsonSerializer.Serialize(s.Definition, RequestDto.JsonOptions));

    protected override async Task OnInitializedAsync()
    {

        await Reload();
        if (Copy && Error is null) FromTicket();
        else if (DynamicSetup && Error is null) NewDynamic();
    }

    private bool LoadingPools;
    private async Task Reload()
    {
        ClearRemoval();
        LoadingPools = true;
        CataloguePath = Ws.DatabasePath;
        Error = null;
        try
        {
            Rows = [];
            if (File.Exists(Ws.DatabasePath))
            {
                var path = CataloguePath;
                Rows = await Task.Run(() =>
                {
                    using var db = LoanDatabase.Open(path, readOnly: true);
                    return PoolSnapshot.List(db);
                });
            }
            Select(Rows.FirstOrDefault(s => s.Pool.Id == Selected?.Pool.Id) ?? Rows.FirstOrDefault());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
        finally { LoadingPools = false; }
    }

    private void Select(PoolSnapshot? s)
    {
        Error = null;
        Confirmation = null;
        if (SingleRemoval) ClearRemoval();
        Selected = s;
        Valuation = s?.AsOf ?? Ws.Dto.ValuationDate;
    }

    private void ChooseRevision(ChangeEventArgs e) => Select(History.First(r => r.Revision.ToString() == e.Value?.ToString()));

    private void Cancel()
    {
        ClearRemoval();
        Pending = null;
        Draft = null;
        ManualGroups = null;
        Previous = 0;
        Confirmation = null;
        Error = null;
    }

    private void New(bool database)
    {
        Cancel();
        Draft = new() { FromLoans = database, Month = database ? "" : Ws.Dto.ValuationDate.ToString("yyyy-MM") };
    }

    private void NewDynamic()
    {
        New(true);
        Draft!.DynamicWac = true;
        Draft.Grouping = new();
    }

    private void ChangeProjection(ChangeEventArgs e)
    {
        var d = Draft!;
        d.DynamicWac = e.Value?.ToString() == "dynamic";
        // New pools start with automatic grouping. Respect existing manual revisions and groups.
        if (d.DynamicWac && !d.FromLoans && Previous == 0 && ManualGroups == null && d.OriginalFace == null)
        {
            d.FromLoans = true;
            d.Month = "";
        }
        ProjectionChanged();
    }

    private void ProjectionChanged()
    {
        Pending = null;
        Error = null;
        var d = Draft!;
        if (d.Cohorts != null) ManualGroups = d.Cohorts;
        d.Cohorts = d.DynamicWac && !d.FromLoans ? ManualGroups ?? [] : null;
        if (d.FromLoans) d.Burnout = null;
        if (d.DynamicWac && d.FromLoans) d.Grouping ??= new();
    }

    private void ExampleGroups()
    {
        var d = Draft!;
        int age = Math.Min(60, Math.Max(0, d.Term - 1));
        d.Coupon ??= .055;
        d.Cohorts = [new(500_000, .06, d.Term, 0, 0), new(500_000, .07, d.Term - age, age, 0)];
        Error = null;
    }

    private void ChangeSource(ChangeEventArgs e)
    {
        Draft!.FromLoans = e.Value?.ToString() == "loans";
        ProjectionChanged();
        var date = Ws.Dto.ValuationDate;
        if (Draft.DynamicWac && date.Day < DateTime.DaysInMonth(date.Year, date.Month) && date.Year > 1)
            date = date.AddMonths(-1);
        Draft.Month = Draft.FromLoans ? "" : date.ToString("yyyy-MM");
        Pending = null;
        Error = null;
    }

    private void ProgramChanged() => Draft!.Agency = Draft.Program == "UMBS" ? "FRE" : "GNM";

    private void FromTicket()
    {
        try
        {
            var p = RequestMapper.BuildPool(Ws.Dto);
            if (Ws.Dto.Structure.Type.Equals("cmo", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Define CMO tranches in Request JSON.");
            New(false);
            Draft = Draft! with
            {
                Id = p.Id, OriginalFace = p.Balance, Wac = p.Wac, Coupon = p.NetCoupon, Wam = p.Wam, Wala = p.Wala,
                DynamicWac = p.Cohorts != null, Cohorts = p.Cohorts?.ToArray(),
                Term = p.Cohorts?.Max(c => c.RemainingTerm + c.Age) ?? p.Wam + p.Wala, Burnout = p.InitialBurnout,
                Program = p.PaymentDelayDays switch { 14 => "Ginnie I", 19 => "Ginnie II", _ => "UMBS" },
                Structure = Ws.Dto.Structure.Type.Equals("strips", StringComparison.OrdinalIgnoreCase) ? "strips" : "passThrough"
            };
            ProgramChanged();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
    }

    private void Edit(PoolSnapshot s, bool duplicate)
    {
        Cancel();
        Previous = duplicate ? 0 : s.Revision;
        Draft = duplicate ? s.Definition with { Id = "", Cusip = null } : s.Definition with { };
    }

    private void Refresh(PoolSnapshot s)
    {
        Edit(s, false);
        Draft!.Month = "";
    }

    private async Task Import(InputFileChangeEventArgs e)
    {
        try
        {
            await using var stream = e.File.OpenReadStream(4_000_000);
            var options = new JsonSerializerOptions(RequestDto.JsonOptions)
            {
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
            };
            var definition = await JsonSerializer.DeserializeAsync<PoolDefinition>(stream, options);
            if (definition is null || definition.Month is null)
                throw new InvalidDataException("Select an exported pool definition.");
            _ = definition.Delay;
            if (definition.Cohorts?.Any(c => c is null) == true)
                throw new InvalidDataException("A borrower group is missing from the definition.");
            Cancel();
            Draft = definition;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
    }

    private async Task Preview()
    {
        Error = null;
        Pending = null;
        Busy = true;
        try
        {
            bool automatic = string.IsNullOrWhiteSpace(Draft!.Id);
            var d = Draft with { Id = EffectiveId };
            if (Previous == 0 && Latest.Any(s => s.Pool.Id.Equals(d.Id.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Pool ID already exists. Choose another ID or edit the saved pool.");
            if (d.FromLoans && Jobs.Running) throw new InvalidOperationException("Wait for the current data job to finish.");
            var path = Ws.DatabasePath;
            Pending = await Task.Run(() =>
            {
                using var db = d.FromLoans ? LoanDatabase.Open(path, readOnly: true) : null;
                return d.Preview(db);
            });
            Draft = Pending.Definition with { Id = automatic ? "" : Pending.Definition.Id };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private async Task Save()
    {
        if (Busy || Draft is null) return;
        if (!PreviewMatches) await Preview();
        if (!PreviewMatches || Pending is not { } snapshot) return;
        Busy = true;
        try
        {
            var path = Ws.DatabasePath;
            var previous = Previous;
            Selected = await Task.Run(() =>
            {
                using var db = LoanDatabase.Open(path);
                return snapshot.Save(db, previous);
            });
            var saved = Selected;
            Search = "";
            Cancel();
            await Reload();
            if (Error is null && !Rows.Any(s => s.Pool.Id == saved.Pool.Id && s.Revision == saved.Revision))
                Error = "Could not confirm the saved revision. Check the selected SQLite file and reload.";
            if (Error is null)
                Confirmation = $"Saved {saved.Pool.Id} · revision {saved.Revision} · {saved.Definition.Month} to {path}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
        finally { Busy = false; }
    }

    private void OpenBuilder(PoolSnapshot snap)
    {
        try
        {
            Ws.UsePool(snap, Valuation);
            Nav.NavigateTo("/");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
    }
}
