"""Helpers for the qmbs research notebooks.

Two ways to reach the pricer from Python:

* ``run(...)``      – call the .NET CLI (``qmbs``) with a JSON request and get JSON back. This exercises the
                      full production stack (curve build, calibration, OAS, risk, CMO waterfall).
* ``data(...)``     – query the local loan database (``qmbs data``): cohort pools, historical speeds, curves.
* ``Kernel``        – call the C# Monte Carlo kernel (Qmbs.Kernels.ManagedKernel) in-process through pythonnet
                      for fast, low-level experiments (path fans, prepayment-parameter sweeps) on numpy arrays.
"""

from __future__ import annotations

import copy
import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
CLI_PROJECT = ROOT / "src" / "Qmbs.Cli"
CLI_DLL = CLI_PROJECT / "bin" / "Release" / "net10.0" / "qmbs.dll"
EXAMPLES = ROOT / "examples"


# --------------------------------------------------------------------------------------------- CLI

def _sources_newer_than(target: Path) -> bool:
    """True when any C# source or project file under src/ changed after ``target`` was built."""
    built = target.stat().st_mtime
    return any(p.stat().st_mtime > built
               for pattern in ("*.cs", "*.csproj") for p in (ROOT / "src").rglob(pattern)
               if "/bin/" not in p.as_posix() and "/obj/" not in p.as_posix())


def ensure_built(force: bool = False) -> Path:
    """Builds the CLI in Release when missing, out of date with src/, or forced; returns the path to qmbs.dll."""
    if force or not CLI_DLL.exists() or _sources_newer_than(CLI_DLL):
        subprocess.run(["dotnet", "build", str(CLI_PROJECT), "-c", "Release", "-nologo", "-v", "q"],
                       check=True, cwd=ROOT)
    return CLI_DLL


def load_example(name: str) -> dict:
    """Loads examples/<name>.json (comments allowed) into a dict that can be modified and passed to run()."""
    text = (EXAMPLES / f"{name}.json").read_text()
    text = re.sub(r"^\s*//.*$", "", text, flags=re.MULTILINE)
    return json.loads(text)


def run(command: str, request: dict | str | Path, *args: str) -> dict | list:
    """Runs ``qmbs <command> <request> --json [args]`` and returns the parsed JSON output."""
    dll = ensure_built()
    tmp = None
    if isinstance(request, dict):
        tmp = tempfile.NamedTemporaryFile("w", suffix=".json", delete=False)
        json.dump(request, tmp)
        tmp.close()
        path = tmp.name
    else:
        path = str(request)
    try:
        proc = subprocess.run(["dotnet", str(dll), command, path, "--json", *map(str, args)],
                              capture_output=True, text=True, cwd=ROOT)
        if proc.returncode != 0:
            raise RuntimeError(f"qmbs {command} failed ({proc.returncode}): {proc.stderr.strip()}")
        return json.loads(proc.stdout)
    finally:
        if tmp is not None:
            os.unlink(tmp.name)


def data(subcommand: str, *args: str, db: str | Path | None = None) -> dict | list:
    """Runs ``qmbs data <subcommand> ... --json`` (summary, pool, speeds, curve) against the loan database.

    Example: ``pd.DataFrame(data("speeds", "--agency", "FRE", "--vintage", "2021", "--rate", "0.0275:0.03125"))``.
    ``db`` defaults to $QMBS_DB, then data/qmbs.db under the repository root.
    """
    dll = ensure_built()
    db = db or os.environ.get("QMBS_DB") or ROOT / "data" / "qmbs.db"
    proc = subprocess.run(["dotnet", str(dll), "data", subcommand, *map(str, args), "--db", str(db), "--json"],
                          capture_output=True, text=True, cwd=ROOT)
    if proc.returncode != 0:
        raise RuntimeError(f"qmbs data {subcommand} failed ({proc.returncode}): {proc.stderr.strip()}")
    return json.loads(proc.stdout)


def with_changes(request: dict, **changes) -> dict:
    """Deep-copies a request and applies dotted-path changes, e.g. with_changes(r, **{"prepayment.type": "psa"})."""
    out = copy.deepcopy(request)
    for dotted, value in changes.items():
        node = out
        *parents, leaf = dotted.split(".")
        for key in parents:
            node = node.setdefault(key, {})
        node[leaf] = value
    return out


# ------------------------------------------------------------------------------------ kernel (pythonnet)

_clr = None


def _dotnet():
    """Loads the .NET runtime and the qmbs assemblies into this Python process once; returns the namespace."""
    global _clr
    if _clr is None:
        dll = ensure_built()
        from pythonnet import load
        load("coreclr", runtime_config=str(dll.with_name("qmbs.runtimeconfig.json")))
        import clr
        sys.path.append(str(dll.parent))
        clr.AddReference("Qmbs.Core")
        clr.AddReference("Qmbs.Kernels")
        import System
        from System.Runtime.InteropServices import Marshal
        import Qmbs.Core
        import Qmbs.Kernels
        _clr = type("Clr", (), {"System": System, "Marshal": Marshal, "Core": Qmbs.Core, "Kernels": Qmbs.Kernels})
    return _clr


def _to_net(a) -> object:
    """numpy → System.Double[] (one memcpy)."""
    net = _dotnet()
    a = np.ascontiguousarray(a, dtype=float).ravel()
    out = net.System.Array.CreateInstance(net.System.Double, a.size)
    net.Marshal.Copy(net.System.IntPtr(a.ctypes.data), out, 0, a.size)
    return out


def _to_numpy(a, shape) -> np.ndarray:
    """System.Double[] → numpy (one memcpy)."""
    out = np.empty(shape)
    _dotnet().Marshal.Copy(a, 0, _dotnet().System.IntPtr(out.ctypes.data), out.size)
    return out


class Kernel:
    """The C# kernel used by the pricer (Qmbs.Kernels.ManagedKernel), called in-process through pythonnet.

    Same code, same random streams as the CLI, so a notebook price matches ``run("price", ...)`` exactly.
    """

    CONTINUOUS, SIMPLE = 0, 1

    def __init__(self):
        net = _dotnet()
        self._k = net.Kernels.ManagedKernel.Instance
        self.version = str(self._k.GetType().Assembly.GetName().Version)

    def simulate(self, *, balance=100.0, wac=0.065, net_coupon=0.06, wam=360, wala=0,
                 alpha, mortgage_intercept, mortgage_slope=1.0, kappa=0.15, sigma=0.012, dt=1 / 12,
                 discounting=SIMPLE, turnover_cpr=0.06, refi_max_cpr=0.35, refi_midpoint=0.0075, refi_slope=200.0,
                 ramp_months=30.0, burnout_beta=0.0, initial_burnout=None, seasonality=None, start_month=0,
                 paths=4096, seed=7, antithetic=True, threads=0) -> dict:
        """Simulates paths; returns dict of [paths, wam] arrays: short_rate, interest, scheduled, prepayment."""
        k = _dotnet().Kernels
        conv = _dotnet().Core.DiscountConvention.Simple if discounting == self.SIMPLE else _dotnet().Core.DiscountConvention.Continuous
        pool = k.PoolSpec(float(balance), float(wac), float(net_coupon), int(wam), int(wala))
        if initial_burnout is not None:
            pool.InitialBurnout = float(initial_burnout)
        rates = k.RatePathSpec(int(wam), float(dt), float(kappa), float(sigma), _to_net(np.broadcast_to(alpha, (wam,))),
                               _to_net(np.broadcast_to(mortgage_intercept, (wam,))), float(mortgage_slope), conv)
        prepay = k.PrepaymentSpec(float(turnover_cpr), float(refi_max_cpr), float(refi_midpoint), float(refi_slope),
                                  float(ramp_months), float(burnout_beta),
                                  _to_net(seasonality if seasonality is not None else np.ones(12)), int(start_month))
        sim = k.SimulationSpec(int(paths), int(seed), bool(antithetic), int(threads))
        ps = self._k.Simulate(pool, rates, prepay, sim)
        out = {name: _to_numpy(getattr(ps, prop), (paths, wam)) for name, prop in
               (("short_rate", "ShortRate"), ("interest", "Interest"), ("scheduled", "ScheduledPrincipal"),
                ("prepayment", "Prepayment"))}
        out["dt"], out["discounting"], out["balance"], out["_paths"] = dt, discounting, balance, ps
        return out

    def present_values(self, sim: dict, cashflows: np.ndarray, spread=0.0, delay_years=0.0) -> np.ndarray:
        """Per-path PV of a [paths, wam] cash-flow matrix, discounting at short rate + spread (+ payment delay)."""
        ps = sim["_paths"]
        pv = self._k.PresentValues(ps, _to_net(cashflows), float(spread), float(delay_years))
        return _to_numpy(pv, (ps.Paths,))

    def price(self, sim: dict, spread=0.0) -> float:
        cf = sim["interest"] + sim["scheduled"] + sim["prepayment"]
        return float(self.present_values(sim, cf, spread).mean() / sim["balance"] * 100)


def implied_cpr(sim: dict) -> np.ndarray:
    """Per-path CPR recovered from the simulated cash flows: SMM = prepay / (balance − scheduled)."""
    principal = sim["scheduled"] + sim["prepayment"]
    balance_begin = sim["balance"] - np.cumsum(principal, axis=1) + principal
    denom = balance_begin - sim["scheduled"]
    smm = np.divide(sim["prepayment"], denom, out=np.zeros_like(denom), where=denom > 1e-9)
    return 1 - (1 - smm) ** 12
