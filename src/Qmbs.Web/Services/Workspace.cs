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
    public CohortStudy? Study { get; set; }
    public SCurveFit? Fit { get; set; }
    public TreasurySnapshot? Treasury { get; set; }

    /// <summary>Last prepayment-model calibration to the loan history; independent of the deal until applied.</summary>
    public PrepaymentCalibration? Calibration { get; set; }

    /// <summary>Raised after the request or the valuation changes, so other components can re-render.</summary>
    public event Action? Changed;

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

    public void LoadTemplate(string name)
    {
        TemplateName = name;
        Dto = RequestDto.Load(Templates[name]);
        Deal = null;
        _results.Clear();
        Error = null;
        Changed?.Invoke();
    }

    /// <summary>Replaces the request with one that did not come from a template file.</summary>
    public void ReplaceRequest(RequestDto dto)
    {
        Dto = dto;
        TemplateName = null;
        MarkEdited();
    }

    /// <summary>Call after editing <see cref="Dto"/> in place.</summary>
    public void MarkEdited()
    {
        if (Deal is not null) Stale = true;
        Changed?.Invoke();
    }

    /// <summary>Values the current request on a worker thread.</summary>
    public async Task PriceAsync()
    {
        Busy = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            var dto = DealTemplates.Clone(Dto);
            Deal = await Task.Run(() => _desk.Price(dto));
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
