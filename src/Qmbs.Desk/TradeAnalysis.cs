using Qmbs.Requests;

namespace Qmbs.Desk;

public enum TradeQuestion { FairValue, RelativeValue, Rates, Prepayments, Hedge, MarkToMarket }

public sealed record TradeResult(PricedDeal Deal, double Face, double? FairPrice = null,
    IReadOnlyList<ScenarioRow>? Scenarios = null, HedgeSummary? Hedge = null, HorizonRisk? Horizon = null);

/// <summary>Run a pass-through analysis on a private copy and keep the exact priced inputs for export.</summary>
public sealed record TradeAnalysis(TradeQuestion Question, double? Position = null, double ShiftBp = 50, double Speed = 1.25,
    int HorizonMonths = 1, double Confidence = .95)
{
    public TradeResult Run(DeskEngine desk, RequestDto inputs)
    {
        var dto = DealTemplates.Clone(inputs);
        if (!dto.Structure.Type.Equals("passThrough", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a pass-through or use Pricer for strips and CMOs.");
        if (Position is <= 0 || Position.HasValue && !double.IsFinite(Position.Value))
            throw new ArgumentException("Position face must be positive.");
        if (Question == TradeQuestion.FairValue) dto.MarketPrices = null;
        if (Question == TradeQuestion.RelativeValue && dto.MarketPrices?.GetValueOrDefault(dto.Collateral.Id) is not > 0)
            throw new ArgumentException("Enter a positive market price per 100 for the pool.");
        if (Question == TradeQuestion.Hedge && (!dto.Risk.Compute || dto.Risk.KeyRateTenors is not { Count: > 0 }))
            throw new ArgumentException("Enable effective risk and enter key rates to build the hedge.");
        if (Question == TradeQuestion.Rates && (!double.IsFinite(ShiftBp) || ShiftBp <= 0))
            throw new ArgumentException("Enter a positive rate shock in basis points.");
        if (Question == TradeQuestion.Prepayments && (!double.IsFinite(Speed) || Speed <= 1))
            throw new ArgumentException("Enter a faster speed multiplier above 1.");

        var deal = desk.Price(dto);
        var security = deal.Quoted.Single();
        var face = Position ?? security.Face;
        var result = new TradeResult(deal, face);
        return Question switch
        {
            TradeQuestion.FairValue => result with { FairPrice = security.Price },
            TradeQuestion.RelativeValue => result with { FairPrice = desk.Service.Value(deal.Request with
                { MarketPrices = null, Settings = deal.Request.Settings with { ComputeRisk = false, KeyRateTenors = null } })
                .Securities.Single().Price },
            TradeQuestion.Rates => result with { Scenarios = desk.RateShocks(deal, [-ShiftBp, 0, ShiftBp]) },
            TradeQuestion.Prepayments => result with { Scenarios = desk.PrepaymentScan(deal, [1 / Speed, 1, Speed]) },
            TradeQuestion.MarkToMarket => result with { Horizon = HorizonRisk.Calculate(desk, deal, face, HorizonMonths, Confidence) },
            TradeQuestion.Hedge => result with { Hedge = Hedging.Build(deal, security, face) },
            _ => throw new ArgumentOutOfRangeException(nameof(Question))
        };
    }
}
