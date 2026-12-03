using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace OpenCS.Services;

/// <summary>Поле параметров вида задачи: имя в JSON, тип, умолчание, варианты, описание, вложенные поля.</summary>
/// <param name="Name">Имя поля в JSON (как в <c>params</c>).</param>
/// <param name="Type">Тип JSON: <c>number</c>, <c>integer</c>, <c>boolean</c>, <c>string</c>, <c>object</c>, <c>array</c>.</param>
/// <param name="Nullable">Допускает <c>null</c> (поле можно не задавать — тогда действует умолчание или «нет»).</param>
/// <param name="Default">Значение у новой задачи (как пишет окно задачи); null — не задано.</param>
/// <param name="Values">Допустимые варианты перечисления; null — не перечисление.</param>
/// <param name="Description">Описание из документации класса параметров (смысл, единицы, пункт нормы).</param>
/// <param name="Fields">Поля вложенного объекта или элемента массива объектов.</param>
/// <param name="ItemType">Тип элемента массива (<c>number</c>, <c>object</c>, …); null — не массив.</param>
public sealed record CalcTaskParamField(
    string Name, string Type, bool Nullable, JsonNode? Default, IReadOnlyList<string>? Values, string? Description,
    IReadOnlyList<CalcTaskParamField>? Fields, string? ItemType);

/// <summary>Класс параметров вида и его поля (у вида их может быть несколько — поля объединяются в одном <c>params</c>).</summary>
public sealed record CalcTaskParamGroup(string TypeName, string? Description, IReadOnlyList<CalcTaskParamField> Fields);

/// <summary>
/// Справочник параметров расчётных задач для консоли (<c>opencs describe task</c>) и сообщений об ошибках: имена
/// полей и их вложенность — по тем же правилам, что проверка <see cref="CalcTaskAuthoring"/>; умолчания — из нового
/// объекта параметров; описания — из XML-документации сборок (файл <c>*.xml</c> рядом с <c>*.dll</c>; нет файла —
/// описаний нет, остальное выдаётся).
/// </summary>
public static class CalcTaskParamsCatalog
{
    const int MaxDepth = 5;

    static readonly ConcurrentDictionary<string, IReadOnlyList<CalcTaskParamGroup>> Cache = new(StringComparer.Ordinal);

    /// <summary>Поля параметров вида по классам параметров; пусто — вид неизвестен.</summary>
    public static IReadOnlyList<CalcTaskParamGroup> Describe(string kind) => Cache.GetOrAdd(kind, k =>
    {
        var spec = CalcTaskKinds.Get(k);
        if (spec == null) return [];
        return spec.ParamTypes.Select(pt =>
        {
            var opts = CalcTaskAuthoring.StrictOptions(pt);
            var defaults = Defaults(pt.Type, opts);
            return new CalcTaskParamGroup(pt.Type.Name, XmlDocs.Summary(pt.Type),
                Fields(pt.Type, opts, defaults, 0, [pt.Type]));
        }).ToList();
    });

    /// <summary>Поля произвольного класса параметров (мастера схем) по его JSON-опциям и XML-документации.</summary>
    public static CalcTaskParamGroup DescribeType(Type type, JsonSerializerOptions options) =>
        new(type.Name, XmlDocs.Summary(type), Fields(type, options, Defaults(type, options), 0, [type]));

    /// <summary>Имена полей верхнего уровня (без устаревших), по алфавиту — для сообщения о неизвестном параметре.</summary>
    public static IReadOnlyList<string> ParamNames(string kind) =>
        Describe(kind).SelectMany(g => g.Fields).Select(f => f.Name).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();

    /// <summary>Свойства для справочника: читаемые из JSON, без устаревших (Legacy*, [Obsolete]).</summary>
    static IEnumerable<PropertyInfo> Visible(Type type) =>
        CalcTaskAuthoring.JsonProperties(type)
            .Where(p => !p.Name.StartsWith("Legacy", StringComparison.Ordinal) && p.GetCustomAttribute<ObsoleteAttribute>() == null
                        && p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.MetadataToken);

    static JsonObject? Defaults(Type type, JsonSerializerOptions opts)
    {
        try
        {
            var instance = Activator.CreateInstance(type);
            return instance == null ? null : JsonSerializer.SerializeToNode(instance, type, opts) as JsonObject;
        }
        catch (Exception e) when (e is MissingMethodException or MemberAccessException or TargetInvocationException
                                       or NotSupportedException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    static List<CalcTaskParamField> Fields(Type type, JsonSerializerOptions opts, JsonObject? defaults, int depth, HashSet<Type> stack)
    {
        var nullability = new NullabilityInfoContext();
        var list = new List<CalcTaskParamField>();
        foreach (var p in Visible(type))
        {
            string name = CalcTaskAuthoring.JsonName(p, opts);
            JsonNode? def = null;
            if (defaults != null && TryGet(defaults, name, opts.PropertyNameCaseInsensitive, out var node)) def = node?.DeepClone();
            bool nullable = System.Nullable.GetUnderlyingType(p.PropertyType) != null
                            || (!p.PropertyType.IsValueType && nullability.Create(p).WriteState == NullabilityState.Nullable);
            list.Add(Field(name, p.PropertyType, nullable, def, XmlDocs.Summary(p), opts, depth, stack));
        }
        return list;
    }

    static bool TryGet(JsonObject obj, string name, bool caseInsensitive, out JsonNode? node)
    {
        if (obj.TryGetPropertyValue(name, out node)) return true;
        if (!caseInsensitive) return false;
        foreach (var (k, v) in obj)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) { node = v; return true; }
        return false;
    }

    static CalcTaskParamField Field(string name, Type declared, bool nullable, JsonNode? def, string? description,
        JsonSerializerOptions opts, int depth, HashSet<Type> stack)
    {
        var t = System.Nullable.GetUnderlyingType(declared) ?? declared;
        if (t.IsEnum)
            return new(name, "string", nullable, def, EnumNames(t, opts), description, null, null);
        if (Scalar(t) is { } scalar)
            return new(name, scalar, nullable, def, null, description, null, null);
        if (typeof(IDictionary).IsAssignableFrom(t) || ImplementsGeneric(t, typeof(IDictionary<,>)) || t == typeof(JsonObject)
            || t == typeof(JsonNode) || t == typeof(JsonElement) || t == typeof(object))
            return new(name, "object", nullable, def, null, description, null, null);
        if (ElementType(t) is { } item)
        {
            var itemType = System.Nullable.GetUnderlyingType(item) ?? item;
            if (itemType.IsEnum)
                return new(name, "array", nullable, def, EnumNames(itemType, opts), description, null, "string");
            if (ScalarArrayItem(itemType) is { } itemScalar)
                return new(name, "array", nullable, def, null, description, null, itemScalar);
            var itemFields = depth < MaxDepth && stack.Add(itemType)
                ? WithPop(stack, itemType, () => Fields(itemType, opts, Defaults(itemType, opts), depth + 1, stack))
                : null;
            return new(name, "array", nullable, def, null, description, itemFields, "object");
        }
        // Вложенный объект: умолчания — из умолчания поля, иначе из нового объекта своего типа.
        var sub = depth < MaxDepth && stack.Add(t)
            ? WithPop(stack, t, () => Fields(t, opts, def as JsonObject ?? Defaults(t, opts), depth + 1, stack))
            : null;
        // Умолчание объекта целиком не повторяем: оно разложено по вложенным полям.
        return new(name, "object", nullable, sub != null && def is JsonObject ? null : def, null, description, sub, null);
    }

    static List<CalcTaskParamField> WithPop(HashSet<Type> stack, Type t, Func<List<CalcTaskParamField>> body)
    {
        try { return body(); }
        finally { stack.Remove(t); }
    }

    /// <summary>Варианты перечисления в виде, в котором их пишет JSON: по политике имён опций (у задач — как есть).</summary>
    static string[] EnumNames(Type t, JsonSerializerOptions opts) =>
        Enum.GetNames(t).Select(n => opts.PropertyNamingPolicy?.ConvertName(n) ?? n).ToArray();

    static string? Scalar(Type t)
    {
        if (t == typeof(bool)) return "boolean";
        if (t == typeof(double) || t == typeof(float) || t == typeof(decimal)) return "number";
        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte)
            || t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte)) return "integer";
        if (t == typeof(string) || t == typeof(char) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(Guid) || t == typeof(TimeSpan)) return "string";
        return null;
    }

    /// <summary>Скаляр или массив скаляров любой вложенности (вершины контура <c>[[x, y]…]</c> → <c>number[]</c>); иначе null.</summary>
    static string? ScalarArrayItem(Type t)
    {
        if (Scalar(t) is { } scalar) return scalar;
        return ElementType(t) is { } inner && ScalarArrayItem(System.Nullable.GetUnderlyingType(inner) ?? inner) is { } name
            ? name + "[]"
            : null;
    }

    static Type? ElementType(Type t)
    {
        if (t == typeof(string)) return null;
        if (t.IsArray) return t.GetElementType();
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return t.GetGenericArguments()[0];
        return t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }

    static bool ImplementsGeneric(Type t, Type generic) =>
        (t.IsGenericType && t.GetGenericTypeDefinition() == generic)
        || t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == generic);

    /// <summary>Описания из XML-документации сборки (<c>Имя.xml</c> рядом с <c>Имя.dll</c>).</summary>
    static class XmlDocs
    {
        static readonly ConcurrentDictionary<Assembly, Dictionary<string, string>?> Files = new();

        public static string? Summary(Type t) => Find(t.Assembly, "T:" + Id(t));

        /// <summary>Описание свойства; у позиционного record — из &lt;param&gt; его типа.</summary>
        public static string? Summary(PropertyInfo p) =>
            p.DeclaringType == null ? null
                : Find(p.DeclaringType.Assembly, $"P:{Id(p.DeclaringType)}.{p.Name}")
                  ?? Find(p.DeclaringType.Assembly, $"T:{Id(p.DeclaringType)}#{p.Name}");

        static string Id(Type t) => (t.FullName ?? t.Name).Replace('+', '.');

        static string? Find(Assembly asm, string id) =>
            Files.GetOrAdd(asm, Load) is { } map && map.TryGetValue(id, out var text) ? text : null;

        static Dictionary<string, string>? Load(Assembly asm)
        {
            try
            {
                if (string.IsNullOrEmpty(asm.Location)) return null;
                string path = Path.ChangeExtension(asm.Location, ".xml");
                if (!File.Exists(path)) return null;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var member in XDocument.Load(path).Descendants("member"))
                {
                    string? name = member.Attribute("name")?.Value;
                    if (name == null) continue;
                    if (member.Element("summary") is { } summary && Text(summary) is { Length: > 0 } text) map[name] = text;
                    // Параметры типа (позиционный record): «T:Тип#Имя».
                    if (name.StartsWith("T:", StringComparison.Ordinal))
                        foreach (var param in member.Elements("param"))
                            if (param.Attribute("name")?.Value is { } pn && Text(param) is { Length: > 0 } pt)
                                map[$"{name}#{pn}"] = pt;
                }
                return map;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return null;
            }
        }

        /// <summary>Текст комментария одной строкой: ссылки — коротким именем, разметка снята, пробелы схлопнуты.</summary>
        static string Text(XElement e)
        {
            var sb = new StringBuilder();
            void Walk(XNode node)
            {
                switch (node)
                {
                    case XText text:
                        sb.Append(text.Value);
                        break;
                    case XElement el when el.Name.LocalName is "see" or "seealso" && !el.Nodes().Any():
                        string? cref = el.Attribute("cref")?.Value;
                        string? word = el.Attribute("langword")?.Value ?? el.Attribute("href")?.Value;
                        sb.Append(cref != null ? cref[(cref.LastIndexOf('.') + 1)..] : word);
                        break;
                    case XElement el when el.Name.LocalName is "paramref" or "typeparamref":
                        sb.Append(el.Attribute("name")?.Value);
                        break;
                    case XElement el:
                        if (el.Name.LocalName is "para" or "br") sb.Append(' ');
                        foreach (var child in el.Nodes()) Walk(child);
                        if (el.Name.LocalName is "para") sb.Append(' ');
                        break;
                }
            }
            foreach (var n in e.Nodes()) Walk(n);
            return string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
