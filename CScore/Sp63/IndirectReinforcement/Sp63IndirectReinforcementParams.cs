namespace CScore.Sp63.IndirectReinforcement;

/// <summary>
/// Параметры сетки косвенного армирования для вычисления μs,xy по формуле (8.86) СП 63.13330.2018.
/// Все линейные размеры — в м, площади — в м².
/// </summary>
/// <param name="Nx">Число стержней сетки в направлении X.</param>
/// <param name="Asx">Площадь поперечного сечения одного стержня сетки в направлении X, м².</param>
/// <param name="Lx">Длина стержня сетки (в осях крайних стержней) в направлении X, м.</param>
/// <param name="Ny">Число стержней сетки в направлении Y.</param>
/// <param name="Asy">Площадь поперечного сечения одного стержня сетки в направлении Y, м².</param>
/// <param name="Ly">Длина стержня сетки (в осях крайних стержней) в направлении Y, м.</param>
/// <param name="AreaEf">Площадь бетона внутри контура сетки A_b,loc,ef, м².</param>
/// <param name="Spacing">Шаг сеток косвенного армирования s, м.</param>
public readonly record struct Sp63IndirectMeshParams(
    int Nx,
    double Asx,
    double Lx,
    int Ny,
    double Asy,
    double Ly,
    double AreaEf,
    double Spacing);

/// <summary>
/// Результат расчёта характеристик бетона с косвенным армированием по Приложению И СП 63.13330.2018
/// (в редакции Изм. № 1).
/// Напряжения — в кПа (конвенция OpenCS), деформации — положительные абсолютные значения.
/// </summary>
/// <param name="MuXy">Коэффициент косвенного армирования μxy (безразмерный).</param>
/// <param name="AlphaRed">Приведённый параметр αred по формуле (И.12).</param>
/// <param name="Phi">Коэффициент эффективности косвенного армирования φ по формуле (И.11).</param>
/// <param name="RbRed">Приведённая прочность сжатию Rb,red по формуле (И.7), кПа (≤ 2·Rb).</param>
/// <param name="IsRbRedCapped">Признак срабатывания ограничения Rb,red ≤ 2·Rb.</param>
/// <param name="EpsB0Red">Деформация в вершине εb0,red по формуле (И.8).</param>
/// <param name="EpsB2Red">Предельная деформация εb2,red по формуле (И.9).</param>
/// <param name="Nu0">Начальный коэффициент секущего модуля ν0 = Rb / Rb,red по формуле (И.13).</param>
public readonly record struct Sp63IndirectReinforcementResult(
    double MuXy,
    double AlphaRed,
    double Phi,
    double RbRed,
    bool IsRbRedCapped,
    double EpsB0Red,
    double EpsB2Red,
    double Nu0);
