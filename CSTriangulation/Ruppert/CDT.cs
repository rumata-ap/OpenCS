using System;
using System.Collections.Generic;
using System.Linq;

namespace CSTriangulation.Ruppert
{
   /// <summary>
   /// Constrained Delaunay Triangulation (CDT).
   ///
   /// 1. Bowyer-Watson с Lawson-флипами, сдвигом координат к центру, пространственным хешем вершин и walking locate.
   /// 2. Восстановление ограничений через флипы и вставку точек пересечения.
   /// 3. Удаление внешних треугольников и треугольников внутри отверстий.
   /// </summary>
   public sealed class CDT
   {
      public readonly Mesh Mesh = new();

      /// <summary>
      /// Внешний контур (CCW) — доступен для рефайнмента.
      /// </summary>
      public Vec2[] OuterVertices => _outer;

      /// <summary>
      /// Отверстия (CW) — доступны для рефайнмента.
      /// </summary>
      public List<Vec2[]> HoleVertices => _holes;

      private List<int> _super = [];
      private Vec2[] _outer = [];
      private List<Vec2[]> _holes = [];
      private List<(Vec2, Vec2)> _segs = [];
      private List<Vec2> _pts = [];

      // Пространственный хеш для O(1) поиска совпадающих вершин.
      private readonly Dictionary<(long, long), List<int>> _vertGrid = [];
      private double _vertTol = Vec2.Eps * 100;
      private double _cellSize = Vec2.Eps * 1000;
      private double _ox, _oy;
      private double _span = 1.0;

      /// <summary>
      /// Задаёт внешний контур (CCW).
      /// </summary>
      public void SetOuter(Vec2[] pts) => _outer = Geo.EnsureCCW(pts);

      /// <summary>
      /// Добавляет отверстие (CW).
      /// </summary>
      public void AddHole(Vec2[] pts) => _holes.Add(Geo.EnsureCW(pts));

      /// <summary>
      /// Добавляет ограниченный отрезок.
      /// </summary>
      public void AddSegment(Vec2 a, Vec2 b) => _segs.Add((a, b));

      /// <summary>
      /// Добавляет обязательную точку.
      /// </summary>
      public void AddPoint(Vec2 p) => _pts.Add(p);

      /// <summary>
      /// Строит CDT и возвращает сетку. Внутри вычисления выполняются в локальной системе
      /// относительно центра области (исключает потерю точности на больших геодезических координатах),
      /// после чего координаты вершин возвращаются в исходную систему.
      /// </summary>
      public Mesh Build()
      {
         _vertGrid.Clear();
         var origOuter = _outer;
         var origHoles = _holes;
         var origSegs = _segs;
         var origPts = _pts;

         double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
         double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
         void Expand(Vec2 v)
         {
            if (v.X < minX) minX = v.X;
            if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Y > maxY) maxY = v.Y;
         }
         foreach (var v in _outer) Expand(v);
         foreach (var h in _holes) foreach (var v in h) Expand(v);
         foreach (var (a, b) in _segs) { Expand(a); Expand(b); }
         foreach (var v in _pts) Expand(v);

         if (!double.IsFinite(minX))
         {
            _ox = _oy = 0.0;
            _span = 1.0;
         }
         else
         {
            _ox = 0.5 * (minX + maxX);
            _oy = 0.5 * (minY + maxY);
            _span = Math.Max(maxX - minX, maxY - minY);
            if (_span <= 0.0) _span = 1.0;
         }

         _vertTol = Math.Max(1e-12, Math.Min(Vec2.Eps * 100, _span * 1e-9));
         _cellSize = Math.Max(_vertTol * 10.0, _span * 1e-4);

         Vec2 Shift(Vec2 v) => new(v.X - _ox, v.Y - _oy);
         _outer = origOuter.Select(Shift).ToArray();
         _holes = origHoles.Select(h => h.Select(Shift).ToArray()).ToList();
         _segs = origSegs.Select(s => (Shift(s.Item1), Shift(s.Item2))).ToList();
         _pts = origPts.Select(Shift).ToList();

         MakeSuper();

         var allPts = new List<Vec2>(_outer.Length + _holes.Sum(h => h.Length) + _segs.Count * 2 + _pts.Count);
         allPts.AddRange(_outer);
         foreach (var h in _holes) allPts.AddRange(h);
         foreach (var (a, b) in _segs) { allPts.Add(a); allPts.Add(b); }
         allPts.AddRange(_pts);

         // Детерминированная пространственная сортировка (змейка по X/Y) ускоряет walking locate в разы.
         var deduped = Dedup(allPts, _vertTol);
         double bin = Math.Max(_vertTol * 10.0, _span / Math.Max(4.0, Math.Sqrt(deduped.Count)));
         deduped.Sort((a, b) =>
         {
            long bxA = (long)Math.Floor(a.X / bin), bxB = (long)Math.Floor(b.X / bin);
            if (bxA != bxB) return bxA.CompareTo(bxB);
            int cmpY = (bxA & 1) == 0 ? a.Y.CompareTo(b.Y) : b.Y.CompareTo(a.Y);
            return cmpY != 0 ? cmpY : a.X.CompareTo(b.X);
         });

         foreach (var p in deduped)
            Insert(p);

         var poly = _outer;
         for (int i = 0; i < poly.Length; i++)
            Enforce(poly[i], poly[(i + 1) % poly.Length]);
         foreach (var hole in _holes)
            for (int i = 0; i < hole.Length; i++)
               Enforce(hole[i], hole[(i + 1) % hole.Length]);
         foreach (var (a, b) in _segs)
            Enforce(a, b);

         RemoveOuter();

         // Возвращаем исходные координаты.
         if (_ox != 0.0 || _oy != 0.0)
         {
            for (int i = 0; i < Mesh.Verts.Count; i++)
               Mesh.Verts[i] = new Vec2(Mesh.Verts[i].X + _ox, Mesh.Verts[i].Y + _oy);
         }
         _outer = origOuter;
         _holes = origHoles;
         _segs = origSegs;
         _pts = origPts;
         _ox = _oy = 0.0;
         _vertGrid.Clear();
         return Mesh;
      }

      /// <summary>
      /// Находит индекс вершины, равной p. Возвращает Nil если не найдена.
      /// </summary>
      public int FindVert(Vec2 p)
      {
         double tol = _vertTol;
         long cx = (long)Math.Floor(p.X / _cellSize);
         long cy = (long)Math.Floor(p.Y / _cellSize);
         if (_vertGrid.Count > 0)
         {
            for (long dx = -1; dx <= 1; dx++)
               for (long dy = -1; dy <= 1; dy++)
               {
                  if (!_vertGrid.TryGetValue((cx + dx, cy + dy), out var bucket)) continue;
                  for (int bi = 0; bi < bucket.Count; bi++)
                  {
                     int vi = bucket[bi];
                     var v = Mesh.Verts[vi];
                     if (Math.Abs(v.X - p.X) <= tol && Math.Abs(v.Y - p.Y) <= tol)
                        return vi;
                  }
               }
            return Mesh.Nil;
         }

         for (int i = 0; i < Mesh.Verts.Count; i++)
         {
            if (Math.Abs(Mesh.Verts[i].X - p.X) <= tol &&
                Math.Abs(Mesh.Verts[i].Y - p.Y) <= tol)
               return i;
         }
         return Mesh.Nil;
      }

      private int RegisterVert(Vec2 p)
      {
         int vi = Mesh.AddVert(p);
         long cx = (long)Math.Floor(p.X / _cellSize);
         long cy = (long)Math.Floor(p.Y / _cellSize);
         var key = (cx, cy);
         if (!_vertGrid.TryGetValue(key, out var bucket))
            _vertGrid[key] = bucket = [];
         bucket.Add(vi);
         return vi;
      }

      // ── суперструктура ──────────────────────────────────────────────
      private void MakeSuper()
      {
         double r = Math.Max(_span * 20.0, 1.0);
         int s0 = Mesh.AddVert(new Vec2(0, 3 * r));
         int s1 = Mesh.AddVert(new Vec2(-3 * r, -3 * r));
         int s2 = Mesh.AddVert(new Vec2(3 * r, -3 * r));
         _super = [s0, s1, s2];
         Mesh.AddTri(s0, s1, s2);
      }

      // ── вспомогательные ─────────────────────────────────────────────
      private static List<Vec2> Dedup(List<Vec2> pts, double tol)
      {
         double q = Math.Max(tol * 0.5, 1e-13);
         var seen = new HashSet<(long, long)>(pts.Count);
         var r = new List<Vec2>(pts.Count);
         foreach (var p in pts)
         {
            var k = ((long)Math.Round(p.X / q), (long)Math.Round(p.Y / q));
            if (seen.Add(k)) r.Add(p);
         }
         return r;
      }

      // ── Bowyer-Watson вставка ────────────────────────────────────────
      /// <summary>
      /// Вставляет точку p в триангуляцию. Возвращает индекс вершины.
      /// </summary>
      public int Insert(Vec2 p)
      {
         int vi = FindVert(p);
         if (vi != Mesh.Nil) return vi;
         int ti = Mesh.Locate(p);
         if (ti == Mesh.Nil) return Mesh.Nil;
         double tol2 = _vertTol * _vertTol;
         for (int k = 0; k < 3; k++)
         {
            int vk = Mesh.Tris[ti][k];
            if (Mesh.Verts[vk].Dist2(p) <= tol2) return vk;
         }
         int ek = OnEdge(p, ti);
         if (ek != Mesh.Nil) return SplitEdge(p, ti, ek);
         return BowyerWatson(p, ti);
      }

      private int OnEdge(Vec2 p, int ti)
      {
         var t = Mesh.Tris[ti];
         for (int k = 0; k < 3; k++)
         {
            var a = Mesh.Verts[t[k]]; var b = Mesh.Verts[t[(k + 1) % 3]];
            if (Geo.OnSegStrict(p, a, b, _vertTol)) return k;
         }
         return Mesh.Nil;
      }

      private int BowyerWatson(Vec2 p, int start)
      {
         var mesh = Mesh;
         var cav = new HashSet<int>();
         var stk = new Stack<int>();
         var inCircleTol = -1e-12 * _span * _span * _span * _span;
         stk.Push(start);
         while (stk.Count > 0)
         {
            int ti = stk.Pop();
            if (ti == Mesh.Nil || !mesh.Alive[ti] || cav.Contains(ti)) continue;
            var t = mesh.Tris[ti];
            var a = mesh.Verts[t[0]]; var b = mesh.Verts[t[1]]; var c = mesh.Verts[t[2]];
            if (Geo.Orient2D(a, b, c) < 0) { (a, c) = (c, a); }
            if (Geo.InCircle(a, b, c, p) > inCircleTol)
            {
               cav.Add(ti);
               for (int k = 0; k < 3; k++)
               {
                  int nb = mesh.Adj[ti][k];
                  if (nb != Mesh.Nil && !cav.Contains(nb)) stk.Push(nb);
               }
            }
         }
         if (cav.Count == 0) return Mesh.Nil;

         var bnd = new List<(int va, int vb, int extNb, int extS)>(cav.Count + 2);
         foreach (int ti in cav)
         {
            var t = mesh.Tris[ti];
            for (int k = 0; k < 3; k++)
            {
               int nb = mesh.Adj[ti][k];
               if (nb == Mesh.Nil || !cav.Contains(nb))
                  bnd.Add((t[k], t[(k + 1) % 3], nb, mesh.AdjS[ti][k]));
            }
         }
         if (bnd.Count == 0) return Mesh.Nil;

         foreach (int ti in cav) mesh.Kill(ti);
         int vp = RegisterVert(p);

         var ntmap = new Dictionary<int, int>(bnd.Count);
         var created = new List<int>(bnd.Count);
         for (int bi = 0; bi < bnd.Count; bi++)
         {
            var (va, vb, _, _) = bnd[bi];
            int nti = mesh.AddTri(vp, va, vb);
            ntmap[va] = nti;
            created.Add(nti);
         }

         for (int bi = 0; bi < bnd.Count; bi++)
         {
            var (va, vb, extNb, extS) = bnd[bi];
            int nti = created[bi];
            if (extNb != Mesh.Nil)
            {
               mesh.Adj[nti][1] = extNb; mesh.AdjS[nti][1] = extS;
               mesh.Adj[extNb][extS] = nti; mesh.AdjS[extNb][extS] = 1;
            }
            if (ntmap.TryGetValue(vb, out int nbTi))
            {
               mesh.Adj[nti][2] = nbTi; mesh.AdjS[nti][2] = 0;
               mesh.Adj[nbTi][0] = nti; mesh.AdjS[nbTi][0] = 2;
            }
         }

         Legalize(vp, created);
         return vp;
      }

      // ── Lawson легализация ───────────────────────────────────────────
      private void Legalize(int vi, List<int> newTris)
      {
         var mesh = Mesh;
         var stk = new Stack<int>(newTris);
         var ins = new HashSet<int>(newTris);
         int lim = Math.Max(mesh.Tris.Count * 4, 500);
         int itr = 0;
         double areaTol = 1e-14 * _span * _span;
         double inCircleTol = 1e-12 * _span * _span * _span * _span;
         while (stk.Count > 0 && itr < lim)
         {
            itr++;
            int ti = stk.Pop(); ins.Remove(ti);
            if (!mesh.Alive[ti]) continue;
            var t = mesh.Tris[ti];
            int kOp = Mesh.Nil;
            for (int k = 0; k < 3; k++)
               if (t[k] != vi && t[(k + 1) % 3] != vi) { kOp = k; break; }
            if (kOp == Mesh.Nil) continue;
            int j = mesh.Adj[ti][kOp];
            if (j == Mesh.Nil || !mesh.Alive[j]) continue;
            int va = t[kOp], vb = t[(kOp + 1) % 3];
            if (mesh.IsCon(va, vb)) continue;
            int kj = mesh.AdjS[ti][kOp];
            int vcI = mesh.Opp(ti, kOp), vdJ = mesh.Opp(j, kj);
            var pa = mesh.Verts[va]; var pb = mesh.Verts[vb];
            var pc = mesh.Verts[vcI]; var pd = mesh.Verts[vdJ];
            double oa = Geo.Orient2D(pa, pb, pc);
            if (Math.Abs(oa) <= areaTol) continue;
            if (oa < 0) { (pa, pb) = (pb, pa); }
            if (Geo.InCircle(pa, pb, pc, pd) > inCircleTol)
            {
               if (mesh.Flip(ti, kOp))
               {
                  if (mesh.Alive[ti] && ins.Add(ti)) stk.Push(ti);
                  if (mesh.Alive[j] && ins.Add(j)) stk.Push(j);
               }
            }
         }
      }

      // ── разбиение ребра ─────────────────────────────────────────────
      private int SplitEdge(Vec2 p, int ti, int k)
      {
         var mesh = Mesh;
         var t = mesh.Tris[ti];
         int va = t[k], vb = t[(k + 1) % 3], vc = t[(k + 2) % 3];
         bool wasCon = mesh.IsCon(va, vb);
         int j = mesh.Adj[ti][k]; int kj = mesh.AdjS[ti][k];
         int vd = Mesh.Nil;
         if (j != Mesh.Nil && mesh.Alive[j]) vd = mesh.Opp(j, kj);

         int k1 = (k + 1) % 3, k2 = (k + 2) % 3;
         int nb1 = mesh.Adj[ti][k1], s1 = mesh.AdjS[ti][k1];
         int nb2 = mesh.Adj[ti][k2], s2 = mesh.AdjS[ti][k2];

         int nbj1 = Mesh.Nil, nbj2 = Mesh.Nil, sj1 = Mesh.Nil, sj2 = Mesh.Nil;
         if (j != Mesh.Nil && mesh.Alive[j])
         {
            int kj1 = (kj + 1) % 3, kj2 = (kj + 2) % 3;
            nbj1 = mesh.Adj[j][kj1]; sj1 = mesh.AdjS[j][kj1];
            nbj2 = mesh.Adj[j][kj2]; sj2 = mesh.AdjS[j][kj2];
         }

         mesh.Kill(ti);
         if (j != Mesh.Nil && mesh.Alive[j]) mesh.Kill(j);
         if (wasCon) mesh.Constrained.Remove((Math.Min(va, vb), Math.Max(va, vb)));

         int vp = RegisterVert(p);
         int ta = mesh.AddTri(va, vp, vc);
         int tb = mesh.AddTri(vp, vb, vc);
         mesh.Link(ta, 1, tb, 2);
         if (nb1 != Mesh.Nil) mesh.Link(tb, 1, nb1, s1);
         if (nb2 != Mesh.Nil) mesh.Link(ta, 2, nb2, s2);

         var newTris = new List<int> { ta, tb };
         if (j != Mesh.Nil && vd != Mesh.Nil)
         {
            int tc = mesh.AddTri(vb, vp, vd);
            int td = mesh.AddTri(vp, va, vd);
            mesh.Link(tc, 1, td, 2);
            mesh.Link(tb, 0, tc, 0);
            mesh.Link(ta, 0, td, 0);
            if (nbj1 != Mesh.Nil) mesh.Link(td, 1, nbj1, sj1);
            if (nbj2 != Mesh.Nil) mesh.Link(tc, 2, nbj2, sj2);
            newTris.Add(tc); newTris.Add(td);
         }

         if (wasCon) { mesh.MarkCon(va, vp); mesh.MarkCon(vp, vb); }
         Legalize(vp, newTris);
         return vp;
      }

      // ── enforce edge ────────────────────────────────────────────────
      private void Enforce(Vec2 pa, Vec2 pb)
      {
         int vaI = FindVert(pa);
         if (vaI == Mesh.Nil) vaI = Insert(pa);
         int vbI = FindVert(pb);
         if (vbI == Mesh.Nil) vbI = Insert(pb);
         if (vaI == Mesh.Nil || vbI == Mesh.Nil || vaI == vbI) return;
         EnforceVV(vaI, vbI, 0);
      }

      private void EnforceVV(int vaI, int vbI, int depth)
      {
         if (depth > 256 || vaI == vbI) return;
         var mesh = Mesh;
         if (mesh.HasEdge(vaI, vbI)) { mesh.MarkCon(vaI, vbI); return; }
         int mid = MidVert(vaI, vbI);
         if (mid != Mesh.Nil)
         {
            EnforceVV(vaI, mid, depth + 1);
            EnforceVV(mid, vbI, depth + 1);
            return;
         }
         Recover(vaI, vbI, depth);
         if (mesh.HasEdge(vaI, vbI)) mesh.MarkCon(vaI, vbI);
      }

      private int MidVert(int vaI, int vbI)
      {
         var mesh = Mesh;
         var pa = mesh.Verts[vaI]; var pb = mesh.Verts[vbI];
         // Обходим треугольники, инцидентные vaI: если другая вершина лежит строго на отрезке — возвращаем её.
         var visited = new HashSet<int>();
         var queue = new Queue<int>();
         foreach (int ti in mesh.VertTris[vaI])
            if (mesh.Alive[ti] && visited.Add(ti)) queue.Enqueue(ti);

         int steps = 0;
         while (queue.Count > 0 && steps++ < 4096)
         {
            int ti = queue.Dequeue();
            if (!mesh.Alive[ti]) continue;
            var t = mesh.Tris[ti];
            for (int k = 0; k < 3; k++)
            {
               int v = t[k];
               if (v == vaI || v == vbI || _super.Contains(v)) continue;
               if (Geo.OnSegStrict(mesh.Verts[v], pa, pb, _vertTol))
                  return v;
            }
            for (int k = 0; k < 3; k++)
            {
               int u = t[k], v = t[(k + 1) % 3];
               if (u == vaI || v == vaI || u == vbI || v == vbI) continue;
               if (Geo.SegCross(pa, pb, mesh.Verts[u], mesh.Verts[v]))
               {
                  int nb = mesh.Adj[ti][k];
                  if (nb != Mesh.Nil && mesh.Alive[nb] && visited.Add(nb))
                     queue.Enqueue(nb);
               }
            }
         }
         return Mesh.Nil;
      }

      private void Recover(int vaI, int vbI, int depth)
      {
         var mesh = Mesh;
         var pa = mesh.Verts[vaI]; var pb = mesh.Verts[vbI];
         int maxIter = Math.Max(64, mesh.Tris.Count);
         for (int iter = 0; iter < maxIter; iter++)
         {
            if (mesh.HasEdge(vaI, vbI)) return;
            var crossing = CrossingWalk(vaI, vbI);
            if (crossing.Count == 0) return;
            bool done = false;
            foreach (var (ti, k) in crossing)
            {
               if (!mesh.Alive[ti]) continue;
               var t = mesh.Tris[ti];
               int u = t[k], v = t[(k + 1) % 3];
               if (mesh.IsCon(u, v))
               {
                  var ip = Geo.SegIntersect(pa, pb, mesh.Verts[u], mesh.Verts[v]);
                  if (ip != null)
                  {
                     int nv = Insert(ip);
                     if (nv != Mesh.Nil && nv != vaI && nv != vbI)
                     { EnforceVV(vaI, nv, depth + 1); EnforceVV(nv, vbI, depth + 1); return; }
                  }
                  continue;
               }
               int j = mesh.Adj[ti][k]; int kj = mesh.AdjS[ti][k];
               if (j == Mesh.Nil || !mesh.Alive[j]) continue;
               int vc = mesh.Opp(ti, k); int vd = mesh.Opp(j, kj);
               if (Geo.SegCross(mesh.Verts[u], mesh.Verts[v], mesh.Verts[vc], mesh.Verts[vd]))
               {
                  if (mesh.Flip(ti, k)) { done = true; break; }
               }
            }
            if (!done)
            {
               foreach (var (ti, k) in crossing)
               {
                  if (!mesh.Alive[ti]) continue;
                  var t = mesh.Tris[ti];
                  int u = t[k], v = t[(k + 1) % 3];
                  if (mesh.IsCon(u, v)) continue;
                  var ip = Geo.SegIntersect(pa, pb, mesh.Verts[u], mesh.Verts[v]);
                  if (ip != null)
                  {
                     int nv = Insert(ip);
                     if (nv != Mesh.Nil && nv != vaI && nv != vbI)
                     { EnforceVV(vaI, nv, depth + 1); EnforceVV(nv, vbI, depth + 1); return; }
                  }
               }
               return;
            }
         }
      }

      /// <summary>Находит рёбра, строго пересекающие отрезок (vaI, vbI), обходом от vaI к vbI.</summary>
      private List<(int, int)> CrossingWalk(int vaI, int vbI)
      {
         var mesh = Mesh;
         var pa = mesh.Verts[vaI]; var pb = mesh.Verts[vbI];
         var r = new List<(int, int)>();
         var seenEdge = new HashSet<(int, int)>();
         var visited = new HashSet<int>();
         var queue = new Queue<int>();

         foreach (int ti in mesh.VertTris[vaI])
            if (mesh.Alive[ti] && visited.Add(ti)) queue.Enqueue(ti);

         while (queue.Count > 0)
         {
            int ti = queue.Dequeue();
            if (!mesh.Alive[ti]) continue;
            var t = mesh.Tris[ti];
            for (int k = 0; k < 3; k++)
            {
               int u = t[k], v = t[(k + 1) % 3];
               if (u == vaI || v == vaI || u == vbI || v == vbI) continue;
               if (!Geo.SegCross(pa, pb, mesh.Verts[u], mesh.Verts[v])) continue;
               var key = (Math.Min(u, v), Math.Max(u, v));
               if (seenEdge.Add(key)) r.Add((ti, k));
               int nb = mesh.Adj[ti][k];
               if (nb != Mesh.Nil && mesh.Alive[nb] && visited.Add(nb))
                  queue.Enqueue(nb);
            }
         }
         return r;
      }

      // ── удаление внешних ─────────────────────────────────────────────
      private void RemoveOuter()
      {
         var mesh = Mesh;
         var sup = new HashSet<int>(_super);
         var outerBox = _outer.Length > 0 ? ComputeBox(_outer) : default;
         var holeBoxes = _holes.Select(ComputeBox).ToArray();
         foreach (int ti in mesh.Live())
         {
            var t = mesh.Tris[ti];
            if (sup.Contains(t[0]) || sup.Contains(t[1]) || sup.Contains(t[2]))
            {
               mesh.Kill(ti);
               continue;
            }
            var v0 = mesh.Verts[t[0]]; var v1 = mesh.Verts[t[1]]; var v2 = mesh.Verts[t[2]];
            double cx = (v0.X + v1.X + v2.X) / 3.0;
            double cy = (v0.Y + v1.Y + v2.Y) / 3.0;
            var c = new Vec2(cx, cy);
            if (_outer.Length > 0)
            {
               if (cx < outerBox.MinX || cx > outerBox.MaxX || cy < outerBox.MinY || cy > outerBox.MaxY ||
                   !Geo.PointInPoly(c, _outer))
               {
                  mesh.Kill(ti);
                  continue;
               }
            }
            for (int h = 0; h < _holes.Count; h++)
            {
               var hb = holeBoxes[h];
               if (cx >= hb.MinX && cx <= hb.MaxX && cy >= hb.MinY && cy <= hb.MaxY &&
                   Geo.PointInPoly(c, _holes[h]))
               {
                  mesh.Kill(ti);
                  break;
               }
            }
         }
      }

      private static (double MinX, double MinY, double MaxX, double MaxY) ComputeBox(Vec2[] ring)
      {
         double minX = ring[0].X, maxX = ring[0].X, minY = ring[0].Y, maxY = ring[0].Y;
         for (int i = 1; i < ring.Length; i++)
         {
            if (ring[i].X < minX) minX = ring[i].X;
            if (ring[i].X > maxX) maxX = ring[i].X;
            if (ring[i].Y < minY) minY = ring[i].Y;
            if (ring[i].Y > maxY) maxY = ring[i].Y;
         }
         return (minX, minY, maxX, maxY);
      }
   }
}
