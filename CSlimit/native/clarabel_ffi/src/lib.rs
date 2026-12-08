//! Проба: ЛП через Clarabel (Apache 2.0) для OpenCS/CSlimit. min qᵀx, Ax + s = b, s ∈ {0}^nz × R+^nn.
use clarabel::algebra::*;
use clarabel::solver::*;
use std::slice;

/// info_out: [статус, цель, время решения (с), итерации]. Статус: 1 — решено, 2 — несовместна,
/// 3 — неограничена, 4 — решено с пониженной точностью, прочее — сбой. Возврат: 0 — вызов прошёл, −1 — паника.
#[no_mangle]
pub unsafe extern "C" fn clarabel_lp_solve(
    n: usize, m: usize, q: *const f64,
    a_colptr: *const usize, a_rowval: *const usize, a_nzval: *const f64, nnz: usize,
    b: *const f64, n_zero: usize, n_nonneg: usize,
    method: i32, max_threads: u32, verbose: i32,
    x_out: *mut f64, z_out: *mut f64, info_out: *mut f64,
) -> i32 {
    let r = std::panic::catch_unwind(|| {
        let q = slice::from_raw_parts(q, n).to_vec();
        let colptr = slice::from_raw_parts(a_colptr, n + 1).to_vec();
        let rowval = slice::from_raw_parts(a_rowval, nnz).to_vec();
        let nzval = slice::from_raw_parts(a_nzval, nnz).to_vec();
        let b = slice::from_raw_parts(b, m).to_vec();
        let a = CscMatrix::new(m, n, colptr, rowval, nzval);
        let p = CscMatrix::<f64>::zeros((n, n));
        let mut cones = Vec::new();
        if n_zero > 0 { cones.push(ZeroConeT(n_zero)); }
        if n_nonneg > 0 { cones.push(NonnegativeConeT(n_nonneg)); }
        let settings = DefaultSettingsBuilder::default()
            .verbose(verbose != 0)
            .direct_solve_method(if method == 1 { "faer".to_string() } else { "qdldl".to_string() })
            .max_threads(max_threads)
            .build().unwrap();
        let mut solver = DefaultSolver::new(&p, &q, &a, &b, &cones, settings).unwrap();
        solver.solve();
        let s = &solver.solution;
        let status = match s.status {
            SolverStatus::Solved => 1.0,
            SolverStatus::PrimalInfeasible | SolverStatus::AlmostPrimalInfeasible => 2.0,
            SolverStatus::DualInfeasible | SolverStatus::AlmostDualInfeasible => 3.0,
            SolverStatus::AlmostSolved => 4.0,
            _ => 9.0,
        };
        slice::from_raw_parts_mut(x_out, n).copy_from_slice(&s.x);
        slice::from_raw_parts_mut(z_out, m).copy_from_slice(&s.z);
        let info = slice::from_raw_parts_mut(info_out, 4);
        info[0] = status; info[1] = s.obj_val; info[2] = s.solve_time; info[3] = s.iterations as f64;
    });
    if r.is_ok() { 0 } else { -1 }
}
