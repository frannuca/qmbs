"""Helpers for the qmbs research notebooks.

Two ways to reach the pricer from Python:

* ``run(...)``      – call the .NET CLI (``qmbs``) with a JSON request and get JSON back. This exercises the
                      full production stack (curve build, calibration, OAS, risk, CMO waterfall).
* ``data(...)``     – query the local loan database (``qmbs data``): cohort pools, historical speeds, curves.
* ``NativeKernel``  – call the C++ kernel directly through ctypes for fast, low-level experiments
                      (path fans, prepayment-parameter sweeps) on numpy arrays.
"""

from __future__ import annotations

import copy
import ctypes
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
NATIVE_DIR = ROOT / "artifacts" / "native"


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


# ------------------------------------------------------------------------------------ native kernel

class _Pool(ctypes.Structure):
    _fields_ = [("balance", ctypes.c_double), ("gross_rate", ctypes.c_double), ("net_coupon", ctypes.c_double),
                ("remaining_term", ctypes.c_int32), ("age", ctypes.c_int32)]


class _RateSpec(ctypes.Structure):
    _fields_ = [("steps", ctypes.c_int32), ("dt", ctypes.c_double), ("kappa", ctypes.c_double),
                ("sigma", ctypes.c_double), ("alpha", ctypes.POINTER(ctypes.c_double)),
                ("mortgage_intercept", ctypes.POINTER(ctypes.c_double)), ("mortgage_slope", ctypes.c_double),
                ("discounting", ctypes.c_int32)]


class _PrepaySpec(ctypes.Structure):
    _fields_ = [("turnover_cpr", ctypes.c_double), ("refi_max_cpr", ctypes.c_double),
                ("refi_midpoint", ctypes.c_double), ("refi_slope", ctypes.c_double),
                ("ramp_months", ctypes.c_double), ("burnout_beta", ctypes.c_double),
                ("seasonality", ctypes.c_double * 12), ("start_calendar_month", ctypes.c_int32)]


class _SimSpec(ctypes.Structure):
    _fields_ = [("paths", ctypes.c_int32), ("seed", ctypes.c_uint64), ("antithetic", ctypes.c_int32),
                ("threads", ctypes.c_int32)]


def _ptr(a: np.ndarray):
    return a.ctypes.data_as(ctypes.POINTER(ctypes.c_double))


class NativeKernel:
    """Thin ctypes binding to libqmbs_kernel (see native/include/qmbs/kernel.h)."""

    CONTINUOUS, SIMPLE = 0, 1

    def __init__(self, path: str | Path | None = None):
        if path is None:
            name = {"darwin": "libqmbs_kernel.dylib", "win32": "qmbs_kernel.dll"}.get(sys.platform, "libqmbs_kernel.so")
            path = NATIVE_DIR / name
        if not Path(path).exists():
            raise FileNotFoundError(f"{path} not found – build it with scripts/build.sh")
        self.lib = ctypes.CDLL(str(path))
        self.lib.qmbs_version.restype = ctypes.c_char_p
        self.lib.qmbs_simulate.restype = ctypes.c_int32
        self.lib.qmbs_present_values.restype = ctypes.c_int32
        self.lib.qmbs_present_values.argtypes = [
            ctypes.POINTER(ctypes.c_double), ctypes.c_int32, ctypes.c_int32, ctypes.c_double, ctypes.c_int32,
            ctypes.c_double, ctypes.c_double, ctypes.POINTER(ctypes.c_double), ctypes.c_int32,
            ctypes.POINTER(ctypes.c_double)]
        self.version = self.lib.qmbs_version().decode()

    def simulate(self, *, balance=100.0, wac=0.065, net_coupon=0.06, wam=360, wala=0,
                 alpha, mortgage_intercept, mortgage_slope=1.0, kappa=0.15, sigma=0.012, dt=1 / 12,
                 discounting=SIMPLE, turnover_cpr=0.06, refi_max_cpr=0.35, refi_midpoint=0.0075, refi_slope=200.0,
                 ramp_months=30.0, burnout_beta=0.0, seasonality=None, start_month=0,
                 paths=4096, seed=7, antithetic=True, threads=0) -> dict:
        """Simulates paths; returns dict of [paths, wam] arrays: short_rate, interest, scheduled, prepayment."""
        alpha = np.ascontiguousarray(np.broadcast_to(np.asarray(alpha, float), (wam,)))
        intercept = np.ascontiguousarray(np.broadcast_to(np.asarray(mortgage_intercept, float), (wam,)))
        pool = _Pool(balance, wac, net_coupon, wam, wala)
        rates = _RateSpec(wam, dt, kappa, sigma, _ptr(alpha), _ptr(intercept), mortgage_slope, discounting)
        season = (ctypes.c_double * 12)(*(seasonality if seasonality is not None else [1.0] * 12))
        prepay = _PrepaySpec(turnover_cpr, refi_max_cpr, refi_midpoint, refi_slope, ramp_months, burnout_beta,
                             season, start_month)
        sim = _SimSpec(paths, seed, 1 if antithetic else 0, threads)
        out = {k: np.empty((paths, wam)) for k in ("short_rate", "interest", "scheduled", "prepayment")}
        status = self.lib.qmbs_simulate(ctypes.byref(pool), ctypes.byref(rates), ctypes.byref(prepay),
                                        ctypes.byref(sim), *(_ptr(out[k]) for k in
                                                             ("short_rate", "interest", "scheduled", "prepayment")))
        if status != 0:
            raise RuntimeError(f"qmbs_simulate failed with status {status}")
        out["dt"], out["discounting"], out["balance"] = dt, discounting, balance
        out["_keep"] = (alpha, intercept)  # keep buffers alive alongside results
        return out

    def present_values(self, sim: dict, cashflows: np.ndarray, spread=0.0, delay_years=0.0, threads=0) -> np.ndarray:
        cf = np.ascontiguousarray(cashflows, dtype=float)
        sr = sim["short_rate"]
        pv = np.empty(sr.shape[0])
        status = self.lib.qmbs_present_values(_ptr(sr), sr.shape[0], sr.shape[1], sim["dt"], sim["discounting"],
                                              spread, delay_years, _ptr(cf), threads, _ptr(pv))
        if status != 0:
            raise RuntimeError(f"qmbs_present_values failed with status {status}")
        return pv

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
