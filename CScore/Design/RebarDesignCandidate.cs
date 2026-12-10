using System.Collections.Generic;

namespace CScore.Design;

/// <summary>Выбранное армирование зоны: число стержней и диаметр.</summary>
/// <param name="Count">Число стержней в зоне.</param>
/// <param name="DiameterMm">Диаметр стержней, мм.</param>
public sealed record RebarDesignZoneChoice(int Count, int DiameterMm);

/// <summary>Вариант армирования по всем зонам раскладки.</summary>
/// <param name="Zones">Выбор по каждой зоне; отсутствующая зона не армируется.</param>
public sealed record RebarDesignCandidate(
    IReadOnlyDictionary<RebarDesignZoneKind, RebarDesignZoneChoice> Zones);
