using System.Diagnostics;
using CSfea.Core;
using CSfea.Materials;
using Xunit.Abstractions;

namespace CSfea.Tests;

/// <summary>Воспроизводимые серии Release. Время не является критерием прохождения.</summary>
public class PlaneBenchmark(ITestOutputHelper output)
{
    [Fact]
    public void Refinement()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_PLANE_BENCH") != "1") return;
        foreach (bool project in new[] { false, true })
            foreach (var (n, steps) in new[] { (8,10),(8,20),(8,40),(8,80),(4,40),(16,40),(32,40) })
            {
                var m = PlaneMeshTests.Ring(n,2*n,project);
                foreach (double p in new[] {190.0,198,199.5,200})
                {
                    bool ok = m.Advance(p,p == 190 ? steps : 4,maxCuts:3);
                    var s = m.Stresses;
                    double spread = Math.Abs(s[0].P-s[1].P);
                    output.WriteLine($"grid {project} {n} {steps} {m.Factor} {m.Displacements[0]:F9} {m.Displacements[2*n]:F9} {spread:F5} {m.Attempts.Count-m.Steps} {m.Attempts[^1].Result}");
                    Assert.True(ok);
                }
            }
    }

    [Fact]
    public void Speed()
    {
        if (Environment.GetEnvironmentVariable("CSFEA_PLANE_BENCH") != "1") return;
        var element = new PlaneQ4([(0,0),(1,0),(1,1),(0,1)]);
        var law = new VonMises(200000,.3,250,0);
        double[] u = [0,0,.005,0,.006,.001,0,0];
        var f = new double[8];
        var k = new double[64];
        var s = new Stress6[4];
        var state = new VonMisesState[4];
        var trial = new VonMisesState[4];
        foreach (bool tangent in new[] {false,true})
        {
            double[] times = new double[7];
            for (int run = -12; run < 7; run++)
            {
                const int count = 50000;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < count; i++)
                    if (element.Evaluate(law,u,state,trial,s,f,tangent ? k : default,out _) != Status.Success)
                        throw new InvalidOperationException();
                double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds/count;
                if (run < 0) continue;
                Assert.Equal(bytes,GC.GetAllocatedBytesForCurrentThread());
                times[run] = ns;
            }
            Array.Sort(times);
            output.WriteLine($"element {tangent} {times[3]:F1} [{times[0]:F1},{times[6]:F1}] {f[0]:G8}");
        }
        foreach (int threads in new[] {1,2,4,Environment.ProcessorCount})
        {
            for (int run = -10; run < 7; run++)
            {
                var m = PlaneMeshTests.Ring(16,32,threads:threads);
                long bytes = GC.GetTotalAllocatedBytes(true);
                long start = Stopwatch.GetTimestamp();
                bool ok = m.Advance(190,19);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes = GC.GetTotalAllocatedBytes(true)-bytes;
                Assert.True(ok);
                if (run < 0) continue;
                output.WriteLine(FormattableString.Invariant($"speed {threads} {ms:F3} {1000*m.AssemblySeconds:F3} {1000*m.SolveSeconds:F3} {1000*m.FactorSeconds:F3} {bytes} {m.Assemblies} {m.Tangents} {m.Solves} {m.LuSolves} {m.Displacements[0]:G12}"));
            }
        }
    }
}
