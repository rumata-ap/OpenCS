namespace CSground.Domain;

/// <summary>Свая свайного фундамента (координаты и размеры в м).</summary>
public sealed class GroundPile
{
    public int Id { get; set; }
    public int FoundationId { get; set; }
    public int Num { get; set; }
    public string Name { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public GroundPileType PileType { get; set; } = GroundPileType.Driven;
    public GroundPileSectionShape SectionShape { get; set; } = GroundPileSectionShape.Square;

    /// <summary>Размер стороны или диаметр сваи (м).</summary>
    public double SizeA { get; set; } = 0.3;

    /// <summary>Вторая сторона прямоугольного сечения (м).</summary>
    public double SizeB { get; set; } = 0.3;

    /// <summary>Длина сваи (м).</summary>
    public double LengthM { get; set; } = 10.0;

    /// <summary>Абсолютная отметка головы сваи (м).</summary>
    public double? ZHead { get; set; }

    /// <summary>Абсолютная отметка острия сваи (м).</summary>
    public double? ZTip { get; set; }

    /// <summary>Класс бетона сваи.</summary>
    public string ConcreteGrade { get; set; } = "";

    /// <summary>Характер работы (висячая / свая-стойка).</summary>
    public GroundPileWorkingMode WorkingMode { get; set; } = GroundPileWorkingMode.Friction;

    public double GammaC { get; set; } = 1.0;
    public double GammaCr { get; set; } = 1.0;
    public double GammaCf { get; set; } = 1.0;
    public string ParamsJson { get; set; } = "{}";
}

/// <summary>Генератор регулярной сетки свай с центрированием и поворотом.</summary>
public static class PileGridGenerator
{
    /// <summary>Создаёт сетку countX × countY свай вокруг (originX, originY) с шагами spacingX, spacingY и поворотом angleDeg.</summary>
    public static List<GroundPile> Generate(
        double originX,
        double originY,
        int countX,
        int countY,
        double spacingX,
        double spacingY,
        double angleDeg,
        GroundPile template)
    {
        if (countX <= 0 || countY <= 0)
            return [];

        var rad = angleDeg * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        var halfW = (countX - 1) * spacingX / 2.0;
        var halfH = (countY - 1) * spacingY / 2.0;

        var result = new List<GroundPile>(countX * countY);
        var num = 1;
        for (var iy = 0; iy < countY; iy++)
        {
            var ly = iy * spacingY - halfH;
            for (var ix = 0; ix < countX; ix++)
            {
                var lx = ix * spacingX - halfW;
                var x = originX + lx * cos - ly * sin;
                var y = originY + lx * sin + ly * cos;
                result.Add(new GroundPile
                {
                    FoundationId = template.FoundationId,
                    Num = num,
                    Name = $"С-{num}",
                    X = Math.Round(x, 4),
                    Y = Math.Round(y, 4),
                    PileType = template.PileType,
                    SectionShape = template.SectionShape,
                    SizeA = template.SizeA,
                    SizeB = template.SizeB,
                    LengthM = template.LengthM,
                    ZHead = template.ZHead,
                    ZTip = template.ZTip,
                    ConcreteGrade = template.ConcreteGrade,
                    WorkingMode = template.WorkingMode,
                    GammaC = template.GammaC,
                    GammaCr = template.GammaCr,
                    GammaCf = template.GammaCf,
                    ParamsJson = template.ParamsJson
                });
                num++;
            }
        }
        return result;
    }
}
