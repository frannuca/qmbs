using Qmbs.Desk;
using Qmbs.Requests;

namespace Qmbs.Web.Services;

/// <summary>
/// The deal a user is working on, shared by every page of one browser session: the editable request, the last
/// valuation of it, and the analyses run on that valuation. Editing the request marks the results stale rather
/// than discarding them, so pages can still show the last run.
/// </summary>
public sealed class Workspace
{
    private readonly DeskEngine _desk;
    private readonly Dictionary<string, object> _results = [];

    public Workspace(DeskEngine desk, QmbsPaths paths)
    {
        _desk = desk;
        Paths = paths;
        DatabasePath = paths.Database;
        var templates = DealTemplates.List(paths.Examples);
        TemplateName = templates.ContainsKey("umbs30_hullwhite") ? "umbs30_hullwhite" : templates.Keys.FirstOrDefault();
        Dto = TemplateName is null ? new RequestDto { ValuationDate = DateOnly.FromDateTime(DateTime.Today) } : RequestDto.Load(templates[TemplateName]);
    }

    public QmbsPaths Paths { get; }
    public string? TemplateName { get; private set; }
    public RequestDto Dto { get; private set; }
    public PricedDeal? Deal { get; private set; }
    public bool Stale { get; private set; }
    public bool Busy { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Loan database used by the data page and by requests that read from it.</summary>
    public string DatabasePath { get; set; }

    /// <summary>Loan-data views of the last cohort and date looked at; independent of the deal.</summary>
    public Qmbs.Data.Storage.DatabaseSummary? DataSummary { get; set; }

    /// <summary>False while <see cref="DataSummary"/> holds counts estimated from the import log (exact counts still running).</summary>
    public bool DataSummaryExact { get; set; }

    /// <summary>Exact table counts being computed for <see cref="DataSummary"/>, if any.</summary>
    public BackgroundRead? Counting { get; set; }

    /// <summary>The cohort analysis in progress (or the last one), with its progress.</summary>
    public BackgroundRead? Analysis { get; set; }

    /// <summary>The study of the loans read so far by <see cref="Analysis"/>; null once it has finished and set <see cref="Study"/>.</summary>
    public CohortStudy? PartialStudy { get; set; }
    public CohortStudy? Study { get; set; }
    public SCurveFit? Fit { get; set; }
    public TreasurySnapshot? Treasury { get; set; }

    /// <summary>Last prepayment-model calibration to the loan history; independent of the deal until applied.</summary>
    public PrepaymentCalibration? Calibration { get; set; }

    /// <summary>Raised after the request or the valuation changes, so other components can re-render.</summary>
    public event Action? Changed;

    /// <summary>Tells the pages that shared state changed without marking the deal as edited (e.g. a new rate fit).</summary>
    public void NotifyChanged() => Changed?.Invoke();

    public IReadOnlyDictionary<string, string> Templates => DealTemplates.List(Paths.Examples);

    public DeskEngine Desk => _desk;

    /// <summary>An analysis result computed from the current <see cref="Deal"/>; cleared whenever the deal is re-valued.</summary>
    public T? Result<T>(string key) where T : class => _results.GetValueOrDefault(key) as T;

    /// <summary>
    /// Runs <paramref name="analysis"/> on the current deal on a worker thread and keeps its result under
    /// <paramref name="key"/>. Returns false (with <see cref="Error"/> set) when there is no deal or it fails.
    /// </summary>
    public async Task<bool> RunAsync<T>(string key, Func<DeskEngine, PricedDeal, T> analysis) where T : class
    {
        if (Deal is not { } deal) return false;
        Busy = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            _results[key] = await Task.Run(() => analysis(_desk, deal));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex.Message;
            return false;
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    private (PoolSnapshot Snapshot, CollateralDto Collateral)? _loadedPool;
    public PoolSnapshot? ActivePool => _loadedPool is { } source && source.Collateral == Dto.Collateral
        && source.Snapshot.Pool.Id == Dto.Collateral.Id && Dto.SourceCollateralVersion is null ? source.Snapshot : null;

    public Workspace CalibrationDraft()
    {
        var draft = new Workspace(_desk, Paths) { DatabasePath = DatabasePath };
        draft.ReplaceRequest(DealTemplates.Clone(Dto));
        if (ActivePool is { } pool) draft._loadedPool = (pool, draft.Dto.Collateral);
        draft.Study = Study;
        return draft;
    }

    public void UsePool(PoolSnapshot snapshot, DateOnly valuation)
    {
        var dto = DealTemplates.Clone(Dto);
        snapshot.Apply(dto, valuation);
        _loadedPool = (snapshot, dto.Collateral);
        Guide = new(TradeQuestion.FairValue);
        GuidedStep = 1;
        GuidedSaved.Clear();
        Study = null;
        Fit = null;
        Calibration = null;
        Deal = null;
        Error = null;
        Stale = false;
        _results.Clear();
        ReplaceRequest(dto);
    }

    public void LoadTemplate(string name)
    {
        InvalidTradePrice = false;
        TemplateName = name;
        Dto = RequestDto.Load(Templates[name]);
        Deal = null;
        GuidedResult = null;
        GuidedSaved.Clear();
        Stale = false;
        _results.Clear();
        Error = null;
        Changed?.Invoke();
    }

    /// <summary>Replaces the request with one that did not come from a template file.</summary>
    public void ReplaceRequest(RequestDto dto)
    {
        Dto = dto;
        InvalidTradePrice = false;
        TemplateName = null;
        MarkEdited();
    }

    /// <summary>Call after editing <see cref="Dto"/> in place.</summary>
    public void MarkEdited()
    {
        GuidedResult = null;
        if (Deal is not null) Stale = true;
        Changed?.Invoke();
    }


    public string? ArchiveWarning { get; private set; }
    public long? ArchivedId { get; private set; }

    public void LoadRun(PricingRun run)
    {
        var dto = DealTemplates.Clone(run.Inputs.Request);
        _loadedPool = run.Inputs.Sources.Pool is { } pool ? (pool, dto.Collateral) : null;
        Guide = run.Inputs.ScenarioDefaults ?? run.Inputs.Analysis ?? new(TradeQuestion.FairValue);
        GuidedStep = run.Inputs.Analysis == null ? 0 : 1;
        GuidedSaved.Clear();
        GuidedStamp = null;
        Deal = null;
        RateFit = null;
        SavedPanel = null;
        ArchivedId = null;
        ArchiveWarning = Error = null;
        Study = null;
        Fit = null;
        Calibration = null;
        Stale = false;
        _results.Clear();
        ReplaceRequest(dto);
    }

    public bool InvalidTradePrice { get; set; }
    public int GuidedStep { get; set; }

    /// <summary>Guided-analysis steps the user has saved. An edit made on a step clears that step and every later one.</summary>
    public HashSet<int> GuidedSaved { get; } = [];

    /// <summary>The request as JSON when the guided analysis last looked, to notice edits made elsewhere.</summary>
    public string? GuidedStamp { get; set; }

    /// <summary>The last rate-model fit and the request (as JSON) it was fitted for; shown while the request is unchanged.</summary>
    public (string Stamp, Qmbs.Models.HullWhiteCalibration Fit)? RateFit { get; set; }
    public (RateModelDto Model, CalibrationDto Panel)? SavedPanel { get; set; }
    public TradeAnalysis Guide { get; set; } = new(TradeQuestion.FairValue);
    public TradeResult? GuidedResult { get; private set; }

    public Task AnalyzeSavedAsync(PricingRun saved, long id, TradeAnalysis? mode) =>
        ValueAsync(mode, saved.Inputs, id);

    private async Task ValueAsync(TradeAnalysis? analysis, RunInputs saved, long parent)
    {
        Busy = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            GuidedResult = null;
            var database = DatabasePath;
            var inputs = saved with { Analysis = analysis };
            var (priced, result) = await Task.Run(() => inputs.Execute(_desk));
            ArchivedId = null;
            ArchiveWarning = null;
            try
            {
                var run = new PricingRun($"{priced.Market.Pool.Id} · {analysis?.Question.ToString() ?? "Pricer"}",
                    inputs with { Request = priced.Dto }, RunOutput.From(priced, result), parent);
                ArchivedId = await Task.Run(() => run.Save(database));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ArchiveWarning = $"Valuation succeeded but saving to run history failed. {e.Message}";
            }
            GuidedResult = result;

            Deal = priced;
            _results.Clear();
            Stale = false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }
}
