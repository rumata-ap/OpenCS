using System.Text.Json;
using System.Text.Json.Nodes;
using CSground.Loads;

namespace CSground.Domain;

/// <summary>Сохраняемые параметры генератора регулярного свайного поля.</summary>
public sealed class GroundPileGridParams
{
    public double OriginX { get; set; }
    public double OriginY { get; set; }
    public int Nx { get; set; } = 2;
    public int Ny { get; set; } = 2;
    public double StepX { get; set; } = 1.0;
    public double StepY { get; set; } = 1.0;
    public double AngleDeg { get; set; }
    public double LengthM { get; set; } = 10.0;
    public double SizeA { get; set; } = 0.3;
    public double SizeB { get; set; } = 0.3;
}

/// <summary>Сохраняемые упругие параметры плиты фундамента для решателя Пастернака (params_json.plate).</summary>
public sealed class GroundFoundationPlateParams
{
    /// <summary>Модуль упругости плиты E (МПа). Null — жёсткий штамп.</summary>
    public double? PlateEMPa { get; set; }

    /// <summary>Коэффициент Пуассона плиты ν.</summary>
    public double PlateNu { get; set; } = 0.2;
}

/// <summary>Фундамент (столбчатый, ленточный, плитный или свайный). Единицы — СИ (м, град, кН/м³).</summary>
public sealed class GroundFoundation
{
    public int Id { get; set; }
    public int StructureId { get; set; }
    public int Num { get; set; }
    public string Name { get; set; } = "";
    public GroundFoundationKind Kind { get; set; } = GroundFoundationKind.Column;

    /// <summary>Признак наличия подвала.</summary>
    public bool Basement { get; set; }

    /// <summary>Ширина подошвы b (м).</summary>
    public double? B { get; set; }

    /// <summary>Длина подошвы l (м).</summary>
    public double? L { get; set; }

    /// <summary>Глубина подвала db (м).</summary>
    public double? Db { get; set; }

    /// <summary>Глубина заложения от уровня планировки d1 (м).</summary>
    public double? D1 { get; set; }

    /// <summary>Высота фундамента / толщина плиты h (м).</summary>
    public double? H { get; set; }

    /// <summary>Угол поворота осей фундамента в плане (град).</summary>
    public double? AlfaDeg { get; set; }

    /// <summary>Толщина слоя грунта выше подошвы hs (м).</summary>
    public double? Hs { get; set; }

    /// <summary>Толщина конструкции пола подвала hcf (м).</summary>
    public double? Hcf { get; set; }

    /// <summary>Удельный вес конструкции пола подвала γcf (кН/м³).</summary>
    public double? Ycf { get; set; } = 22.0;

    /// <summary>Координата X центра фундамента (м).</summary>
    public double? X { get; set; }

    /// <summary>Координата Y центра фундамента (м).</summary>
    public double? Y { get; set; }

    /// <summary>Отметка верха/подошвы фундаментного уровня fl (м).</summary>
    public double? Fl { get; set; }

    /// <summary>Расчётная глубина заложения dl (м).</summary>
    public double? Dl { get; set; }

    /// <summary>Локальная нулевая отметка nl (м).</summary>
    public double? Nl { get; set; }

    /// <summary>JSON-массив [[x, y], ...] вершин контура подошвы/ростверка в глобальных координатах (м).</summary>
    public string ContourJson { get; set; } = "[]";

    /// <summary>Расширяемые параметры по типу фундамента (плитный / свайный / привязка к МКЭ).</summary>
    public string ParamsJson { get; set; } = "{}";

    /// <summary>Читает сохранённые параметры генератора сетки свай из <see cref="ParamsJson"/>.</summary>
    public GroundPileGridParams? GetPileGridParams()
    {
        if (string.IsNullOrWhiteSpace(ParamsJson)) return null;
        try
        {
            var root = JsonNode.Parse(ParamsJson) as JsonObject;
            var node = root?["pileGrid"];
            return node?.Deserialize<GroundPileGridParams>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Записывает параметры генератора сетки свай в узел <c>pileGrid</c> без затирания остальных ключей <see cref="ParamsJson"/>.</summary>
    public void SetPileGridParams(GroundPileGridParams pileGrid)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(string.IsNullOrWhiteSpace(ParamsJson) ? "{}" : ParamsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }
        root["pileGrid"] = JsonSerializer.SerializeToNode(pileGrid);
        ParamsJson = root.ToJsonString();
    }

    /// <summary>Читает настройки формирования расчётного поля контактных давлений из <see cref="ParamsJson"/>.</summary>
    public GroundFoundationFieldParams GetLoadFieldParams()
    {
        if (string.IsNullOrWhiteSpace(ParamsJson)) return new GroundFoundationFieldParams();
        try
        {
            var root = JsonNode.Parse(ParamsJson) as JsonObject;
            var node = root?["loadField"];
            return node?.Deserialize<GroundFoundationFieldParams>() ?? new GroundFoundationFieldParams();
        }
        catch (JsonException)
        {
            return new GroundFoundationFieldParams();
        }
    }

    /// <summary>Записывает настройки формирования расчётного поля давлений в узел <c>loadField</c> без затирания остальных ключей <see cref="ParamsJson"/>.</summary>
    public void SetLoadFieldParams(GroundFoundationFieldParams fieldParams)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(string.IsNullOrWhiteSpace(ParamsJson) ? "{}" : ParamsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }
        root["loadField"] = JsonSerializer.SerializeToNode(fieldParams);
        ParamsJson = root.ToJsonString();
    }

    /// <summary>Читает сохранённые упругие параметры плиты из узла <c>plate</c> в <see cref="ParamsJson"/>.</summary>
    public GroundFoundationPlateParams? GetPlateParams()
    {
        if (string.IsNullOrWhiteSpace(ParamsJson)) return null;
        try
        {
            var root = JsonNode.Parse(ParamsJson) as JsonObject;
            var node = root?["plate"];
            var parsed = node?.Deserialize<GroundFoundationPlateParams>();
            return parsed?.PlateEMPa is > 0 ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Записывает или удаляет упругие параметры плиты в узле <c>plate</c> без затирания остальных ключей <see cref="ParamsJson"/>.</summary>
    public void SetPlateParams(GroundFoundationPlateParams? plate)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(string.IsNullOrWhiteSpace(ParamsJson) ? "{}" : ParamsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }
        if (plate?.PlateEMPa is > 0)
            root["plate"] = JsonSerializer.SerializeToNode(plate);
        else
            root.Remove("plate");
        ParamsJson = root.ToJsonString();
    }
}
