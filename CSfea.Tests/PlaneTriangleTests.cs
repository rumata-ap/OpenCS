using CSfea.Core;
using CSfea.Materials;

namespace CSfea.Tests;

public class PlaneTriangleTests
{
    static TriangleRule Rule(int p) => p == 2 ? TriangleRule.P2 : TriangleRule.P4;

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void InterpolationAndMoments(int p)
    {
        var r = Rule(p);
        var nodes = r.Nodes.Select(n => (x:(double)n.B/p,y:(double)n.C/p)).ToArray();
        for (int i = 0; i < nodes.Length; i++)
        for (int j = 0; j < nodes.Length; j++)
            Assert.Equal(i == j ? 1 : 0,r.Shape(i,nodes[j].x,nodes[j].y).N);
        foreach (var (x,y,w) in r.Points.Append((.17,.33,1d)).Append((.4,.6,1d)))
        {
            Assert.True(w > 0 && x > 0 && y > 0 && x+y <= 1);
            for (int a = 0; a <= p; a++)
            for (int b = 0; b <= p-a; b++)
            {
                double M(double s,double t) => Math.Pow(s,a)*Math.Pow(t,b);
                double v = 0, dx = 0, dy = 0;
                for (int i = 0; i < nodes.Length; i++)
                {
                    var n = r.Shape(i,x,y);
                    double f = M(nodes[i].x,nodes[i].y);
                    v += f*n.N;
                    dx += f*n.X;
                    dy += f*n.Y;
                }
                Assert.Equal(M(x,y),v,12);
                Assert.Equal(a*M(x,y)/x,dx,12);
                Assert.Equal(b*M(x,y)/y,dy,12);
            }
        }
        static double F(int n) => n == 0 ? 1 : n*F(n-1);
        for (int a = 0; a <= 2*p-2; a++)
        for (int b = 0; b <= 2*p-2-a; b++)
            Assert.Equal(F(a)*F(b)/F(a+b+2),
                r.Points.Sum(q => q.W*Math.Pow(q.X,a)*Math.Pow(q.Y,b)),14);
        for (int i = 0; i <= p; i++)
        {
            Assert.Equal(r.Shape(i,.37,0).N,r.Shape(p-i,.63,0).N,13);
            if (p == 2 && i != 1)
                Assert.Equal(0,r.Points.Sum(q => q.W*r.Shape(i,q.X,q.Y).N),14);
        }
    }
}
