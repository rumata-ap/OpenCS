using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>Постановка «Предельное равновесие плит (МПР)»: вид, расчёт, хранение результата.</summary>
public static partial class FemPlateLimitRunner
{
    public const string AnalysisKind = "csfea_limit_plate";
    public const string TaskKind = "fem_limit_plate";

    /// <summary>Сумма эталонной нагрузки по разбивке, кН: давление × площадь нежёстких треугольников + силы в вершинах
    /// (сосредоточенные и от погонных). Учитывает обрезку нагрузок контуром плиты и отверстиями.</summary>
    public static double ReferenceTotal(PlateLimitMesh mesh)
    {
        double sum = 0;
        for (int t = 0; t < mesh.Triangles.Length; t++)
            if (!mesh.RigidTriangle[t]) sum += mesh.TriangleLoad[t] * mesh.TriangleArea(t);
        return sum + mesh.VertexForce.Sum();
    }
}
