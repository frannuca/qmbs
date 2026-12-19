using Qmbs.Kernels;

namespace Qmbs.Prepayment;

/// <summary>A prepayment model that the kernels can evaluate path by path.</summary>
public interface IPrepaymentModel
{
    string Name { get; }

    /// <summary>True if the CPR depends on the simulated mortgage rate (i.e. the model embeds the refinancing option).</summary>
    bool IsRateDependent { get; }

    /// <param name="startCalendarMonth">Calendar month (0 = January) of the first cash-flow period, for seasonality.</param>
    PrepaymentSpec ToSpec(int startCalendarMonth);
}
