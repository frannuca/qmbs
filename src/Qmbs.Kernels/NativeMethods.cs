using System.Reflection;
using System.Runtime.InteropServices;

namespace Qmbs.Kernels;

// Blittable mirrors of the C structs in native/include/qmbs/kernel.h. Field order and types must match exactly.

[StructLayout(LayoutKind.Sequential)]
internal struct NativePool
{
    public double Balance;
    public double GrossRate;
    public double NetCoupon;
    public int RemainingTerm;
    public int Age;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeRateSpec
{
    public int Steps;
    public double Dt;
    public double Kappa;
    public double Sigma;
    public double* Alpha;
    public double* MortgageIntercept;
    public double MortgageSlope;
    public int Discounting;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativePrepaySpec
{
    public double TurnoverCpr;
    public double RefiMaxCpr;
    public double RefiMidpoint;
    public double RefiSlope;
    public double RampMonths;
    public double BurnoutBeta;
    public fixed double Seasonality[12];
    public int StartCalendarMonth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeSimSpec
{
    public int Paths;
    public ulong Seed;
    public int Antithetic;
    public int Threads;
}

internal static unsafe partial class NativeMethods
{
    public const string LibraryName = "qmbs_kernel";

    /// <summary>ABI version this binding was written against; must equal qmbs_abi_version().</summary>
    public const int ExpectedAbiVersion = 1;

    /// <summary>Environment variable that may point at the native library file.</summary>
    public const string LibraryPathVariable = "QMBS_NATIVE_LIB";

    static NativeMethods() => NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);

    [LibraryImport(LibraryName, EntryPoint = "qmbs_abi_version")]
    public static partial int AbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "qmbs_version")]
    public static partial nint Version();

    [LibraryImport(LibraryName, EntryPoint = "qmbs_simulate")]
    public static partial int Simulate(NativePool* pool, NativeRateSpec* rates, NativePrepaySpec* prepay, NativeSimSpec* sim,
        double* shortRate, double* interest, double* scheduledPrincipal, double* prepayment);

    [LibraryImport(LibraryName, EntryPoint = "qmbs_present_values")]
    public static partial int PresentValues(double* shortRate, int paths, int steps, double dt, int discounting,
        double spread, double delayYears, double* cashflows, int threads, double* pvOut);

    /// <summary>Forces the resolver to run and the library to load; returns false (with a reason) if unavailable.</summary>
    public static bool TryLoad(out string? error)
    {
        try
        {
            int abi = AbiVersion();
            if (abi != ExpectedAbiVersion)
            {
                error = $"Native kernel ABI {abi} does not match expected {ExpectedAbiVersion}.";
                return false;
            }
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != LibraryName) return 0;
        string? explicitPath = Environment.GetEnvironmentVariable(LibraryPathVariable);
        if (!string.IsNullOrEmpty(explicitPath) && NativeLibrary.TryLoad(explicitPath, out nint h)) return h;
        if (NativeLibrary.TryLoad(name, assembly, searchPath, out h)) return h;

        // Development fallback: walk up from the app directory looking for artifacts/native.
        string fileName = OperatingSystem.IsWindows() ? "qmbs_kernel.dll"
            : OperatingSystem.IsMacOS() ? "libqmbs_kernel.dylib" : "libqmbs_kernel.so";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "artifacts", "native", fileName);
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out h)) return h;
        }
        return 0;
    }
}
