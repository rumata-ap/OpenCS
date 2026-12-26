namespace CSfea.Materials;

/// <summary>Согласованная касательная радиального возврата Мизеса и Друкера — Прагера.</summary>
internal static class RadialTangent
{
    // n = sₜ/qₜ, dqₜ/dεⱼ = 3G nⱼ с учётом инженерных сдвигов.
    // В упругой ветви a = 1 и dλ = 0. В пластической учитываем поворот девиатора.
    internal static bool Write(Span<double> d, IsotropicElasticity elastic, in Stress6 n, double a,
        double inverseH, double alpha = 0, double kBeta = 0, bool deviatoric = false)
    {
        double threeG = 3 * elastic.G;
        double g = a * elastic.G;
        double v = (deviatoric ? 0 : elastic.K) - 2 * g / 3;
        for (int i = 0; i < 6; i++)
        {
            double flow = (threeG * n[i] + (i < 3 ? kBeta : 0)) * inverseH;
            double normal = i < 3 ? v : 0;
            if (inverseH != 0) normal -= flow * alpha * elastic.K;
            double radial = threeG * ((1 - a) * n[i] - flow);
            // |nⱼ| ≤ 1. Проверяем верхнюю границу для всех элементов строки.
            if (!double.IsFinite(Math.Abs(normal) + Math.Abs(radial) + 2 * g)) return false;
            int row = 6 * i;
            d[row] = normal + radial * n.Xx;
            d[row + 1] = normal + radial * n.Yy;
            d[row + 2] = normal + radial * n.Zz;
            d[row + 3] = radial * n.Xy;
            d[row + 4] = radial * n.Yz;
            d[row + 5] = radial * n.Xz;
            d[row + i] += i < 3 ? 2 * g : g;
        }
        return true;
    }
}
