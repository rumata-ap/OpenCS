using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CSlimit.Lp;

/// <summary>ЛП через Clarabel (Apache 2.0) — внутренняя точка, собственная обёртка clarabel_ffi.dll
/// (исходник — CSlimit/native/clarabel_ffi). Задача переводится в форму Clarabel:
/// min qᵀx, Ax + s = b, s ∈ {0}ⁿᶻ × ℝ₊ⁿⁿ. Равенства (строки и закреплённые столбцы) — нулевой конус;
/// верхняя граница a·x ≤ u — строка (a, u), нижняя a·x ≥ l — (−a, −l); границы столбцов — так же строками.</summary>
public sealed class ClarabelLinearProgramSolver : ILinearProgramSolver
{
    /// <summary>Прямой решатель ККТ-системы: QDLDL (по умолчанию, на наших плитах быстрее) или faer.</summary>
    public ClarabelDirectSolver DirectSolver { get; init; } = ClarabelDirectSolver.Qdldl;
    /// <summary>Потоки faer; 0 — по числу ядер. QDLDL однопоточен.</summary>
    public uint MaxThreads { get; init; } = 1;

    public LpResult Solve(LinearProgram lp, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        var f = ClarabelForm.From(lp);
        var x = new double[lp.Columns];
        var z = new double[f.Rows];
        var info = new double[4];
        int rc;
        try
        {
            rc = ClarabelNative.Solve((nuint)lp.Columns, (nuint)f.Rows, lp.Cost, f.ColPtr, f.RowVal, f.NzVal, (nuint)f.NzVal.Length,
                f.B, (nuint)f.ZeroRows, (nuint)(f.Rows - f.ZeroRows), DirectSolver == ClarabelDirectSolver.Faer ? 1 : 0, MaxThreads, 0,
                x, z, info);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return new(LpStatus.Failed, double.NaN, x, [], sw.Elapsed, 0, $"Clarabel: не загружена обёртка clarabel_ffi ({e.Message})");
        }
        sw.Stop();
        if (rc != 0)
            return new(LpStatus.Failed, double.NaN, x, [], sw.Elapsed, 0, "Clarabel: сбой внутри решателя (паника обёртки clarabel_ffi)");

        var dual = f.RowDual(z, lp.Rows);
        int iterations = (int)info[3];
        return (int)info[0] switch
        {
            1 => new(LpStatus.Optimal, info[1], x, dual, sw.Elapsed, iterations, ""),
            4 => new(LpStatus.Optimal, info[1], x, dual, sw.Elapsed, iterations, "Clarabel: решено с пониженной точностью"),
            2 => new(LpStatus.Infeasible, double.NaN, x, dual, sw.Elapsed, iterations, "задача несовместна"),
            3 => new(LpStatus.Unbounded, double.NegativeInfinity, x, dual, sw.Elapsed, iterations, "целевая функция не ограничена"),
            _ => new(LpStatus.Failed, double.NaN, x, dual, sw.Elapsed, iterations, $"Clarabel: решение не найдено (код статуса {info[0]})"),
        };
    }
}

public enum ClarabelDirectSolver { Qdldl, Faer }

/// <summary>Задача в форме Clarabel: матрица CSC со строками по возрастанию внутри столбца.</summary>
internal sealed class ClarabelForm
{
    public required nuint[] ColPtr, RowVal;
    public required double[] NzVal, B;
    public int Rows, ZeroRows;
    /// <summary>Строки Clarabel для строки ЛП: равенство — Eq; иначе Hi (a, u) и Lo (−a, −l); −1 — нет.</summary>
    public required int[] Eq, Hi, Lo;

    public static ClarabelForm From(LinearProgram lp)
    {
        int n = lp.Columns, mr = lp.Rows;
        var eq = new int[mr]; var hi = new int[mr]; var lo = new int[mr];
        var colEq = new int[n]; var colLo = new int[n]; var colHi = new int[n];
        int r = 0;
        // 1) нулевой конус: строки-равенства, затем закреплённые столбцы
        for (int i = 0; i < mr; i++)
        {
            eq[i] = hi[i] = lo[i] = -1;
            if (lp.RowLower[i] == lp.RowUpper[i]) eq[i] = r++;
        }
        for (int j = 0; j < n; j++)
        {
            colEq[j] = colLo[j] = colHi[j] = -1;
            if (lp.ColLower[j] == lp.ColUpper[j]) colEq[j] = r++;
        }
        int zeroRows = r;
        // 2) неотрицательный конус: строки (верх, затем низ), затем столбцы (низ, затем верх)
        for (int i = 0; i < mr; i++)
        {
            if (eq[i] >= 0) continue;
            if (double.IsFinite(lp.RowUpper[i])) hi[i] = r++;
            if (double.IsFinite(lp.RowLower[i])) lo[i] = r++;
        }
        for (int j = 0; j < n; j++)
        {
            if (colEq[j] >= 0) continue;
            if (double.IsFinite(lp.ColLower[j])) colLo[j] = r++;
            if (double.IsFinite(lp.ColUpper[j])) colHi[j] = r++;
        }
        int rows = r;

        var b = new double[rows];
        var count = new int[n + 1];
        for (int i = 0; i < mr; i++)
        {
            int k = (eq[i] >= 0 ? 1 : 0) + (hi[i] >= 0 ? 1 : 0) + (lo[i] >= 0 ? 1 : 0);
            if (eq[i] >= 0) b[eq[i]] = lp.RowUpper[i];
            if (hi[i] >= 0) b[hi[i]] = lp.RowUpper[i];
            if (lo[i] >= 0) b[lo[i]] = -lp.RowLower[i];
            if (k == 0) continue;
            for (int p = lp.RowStart[i]; p < lp.RowStart[i + 1]; p++) count[lp.ColIndex[p]] += k;
        }
        for (int j = 0; j < n; j++)
        {
            if (colEq[j] >= 0) { b[colEq[j]] = lp.ColUpper[j]; count[j]++; }
            if (colLo[j] >= 0) { b[colLo[j]] = -lp.ColLower[j]; count[j]++; }
            if (colHi[j] >= 0) { b[colHi[j]] = lp.ColUpper[j]; count[j]++; }
        }
        var colPtr = new nuint[n + 1];
        for (int j = 0; j < n; j++) colPtr[j + 1] = colPtr[j] + (nuint)count[j];
        int nnz = (int)colPtr[n];
        var next = new int[n];
        for (int j = 0; j < n; j++) next[j] = (int)colPtr[j];
        var rowVal = new nuint[nnz];
        var nzVal = new double[nnz];
        void Put(int col, int row, double a) { int p = next[col]++; rowVal[p] = (nuint)row; nzVal[p] = a; }

        // Заполнение в порядке возрастания строк Clarabel — строки внутри столбца выходят упорядоченными.
        for (int i = 0; i < mr; i++)
            if (eq[i] >= 0)
                for (int p = lp.RowStart[i]; p < lp.RowStart[i + 1]; p++) Put(lp.ColIndex[p], eq[i], lp.Values[p]);
        for (int j = 0; j < n; j++)
            if (colEq[j] >= 0) Put(j, colEq[j], 1.0);
        for (int i = 0; i < mr; i++)
        {
            if (hi[i] >= 0)
                for (int p = lp.RowStart[i]; p < lp.RowStart[i + 1]; p++) Put(lp.ColIndex[p], hi[i], lp.Values[p]);
            if (lo[i] >= 0)
                for (int p = lp.RowStart[i]; p < lp.RowStart[i + 1]; p++) Put(lp.ColIndex[p], lo[i], -lp.Values[p]);
        }
        for (int j = 0; j < n; j++)
        {
            if (colLo[j] >= 0) Put(j, colLo[j], -1.0);
            if (colHi[j] >= 0) Put(j, colHi[j], 1.0);
        }
        return new() { ColPtr = colPtr, RowVal = rowVal, NzVal = nzVal, B = b, Rows = rows, ZeroRows = zeroRows, Eq = eq, Hi = hi, Lo = lo };
    }

    /// <summary>Цены строк ЛП в соглашении HiGHS (c = Aᵀy + приведённые стоимости): y = z_низ − z_верх, для равенства y = −z.</summary>
    public double[] RowDual(double[] z, int lpRows)
    {
        var y = new double[lpRows];
        for (int i = 0; i < lpRows; i++)
            y[i] = Eq[i] >= 0 ? -z[Eq[i]] : (Lo[i] >= 0 ? z[Lo[i]] : 0) - (Hi[i] >= 0 ? z[Hi[i]] : 0);
        return y;
    }
}

/// <summary>Вызов clarabel_lp_solve. DLL ищется в runtimes\win-x64\native рядом со сборкой, затем обычным порядком.</summary>
internal static partial class ClarabelNative
{
    const string Lib = "clarabel_ffi";

    static ClarabelNative() => NativeLibrary.SetDllImportResolver(typeof(ClarabelNative).Assembly, Resolve);

    static nint Resolve(string name, Assembly asm, DllImportSearchPath? path)
    {
        if (name != Lib) return 0;
        string rid = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "win-x64", var a => $"win-{a.ToString().ToLowerInvariant()}" };
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(asm.Location) ?? "" })
        {
            var file = Path.Combine(dir, "runtimes", rid, "native", Lib + ".dll");
            if (File.Exists(file) && NativeLibrary.TryLoad(file, out var h)) return h;
        }
        return 0; // обычный поиск: рядом с exe, PATH
    }

    /// <summary>info: [статус, цель, собственное время, итерации]. Возврат 0 — вызов прошёл, −1 — паника внутри обёртки.</summary>
    [LibraryImport(Lib, EntryPoint = "clarabel_lp_solve")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    internal static partial int Solve(nuint n, nuint m, double[] q,
        nuint[] colPtr, nuint[] rowVal, double[] nzVal, nuint nnz,
        double[] b, nuint nZero, nuint nNonneg, int method, uint maxThreads, int verbose,
        [Out] double[] x, [Out] double[] z, [Out] double[] info);
}
