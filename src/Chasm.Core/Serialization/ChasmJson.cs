using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Chasm.Core.Content;

namespace Chasm.Core.Serialization;

/// <summary>
/// The single JSON configuration used for every content and save file, so files are written and
/// read identically everywhere (game, tools, tests).
/// </summary>
public static class ChasmJson
{
    private static readonly object _lock = new();

    // Copy-on-write: the array is never mutated once published, so readers can enumerate it
    // without locking while another thread registers an assembly (xUnit runs tests in parallel).
    private static volatile Assembly[] _assemblies = { typeof(ChasmJson).Assembly };

    // Options are cached together with the assembly snapshot they were built from, so a build that
    // raced with RegisterAssembly is never handed out once the assembly list has moved on.
    private static volatile Cached<JsonSerializerOptions>? _options;

    /// <summary>Lets other assemblies (e.g. Game) contribute polymorphic subclasses. Call before first use.</summary>
    public static void RegisterAssembly(Assembly assembly)
    {
        lock (_lock)
        {
            var current = _assemblies;
            if (Array.IndexOf(current, assembly) >= 0) return;
            var next = new Assembly[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = assembly;
            _assemblies = next;
        }
        // Caches keyed on the snapshot invalidate themselves; these resets just free memory early.
        _options = null;
        PolymorphicTypes.Reset();
        Content.DefRegistry.ResetTypeCache();
    }

    /// <summary>An immutable snapshot of the registered assemblies; safe to enumerate from any thread.</summary>
    public static IReadOnlyList<Assembly> Assemblies => _assemblies;

    public static JsonSerializerOptions Options
    {
        get
        {
            var source = _assemblies;
            var cached = _options;
            if (cached is not null && ReferenceEquals(cached.Source, source)) return cached.Value;
            var built = Build();
            _options = new Cached<JsonSerializerOptions>(source, built);
            return built;
        }
    }

    /// <summary>A value computed from a specific <see cref="Assemblies"/> snapshot.</summary>
    internal sealed record Cached<T>(IReadOnlyList<Assembly> Source, T Value);

    private static JsonSerializerOptions Build()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(AddPolymorphism);
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            TypeInfoResolver = resolver,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new Grid.CellCoordJsonConverter());
        options.Converters.Add(new Grid.CellListJsonConverter());
        return options;
    }

    private static void AddPolymorphism(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object) return;
        if (info.Type.GetCustomAttribute<PolymorphicAttribute>(inherit: false) is null) return;

        var poly = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = "$type",
            UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization,
        };
        foreach (var derived in PolymorphicTypes.ConcreteSubtypes(info.Type))
            poly.DerivedTypes.Add(new JsonDerivedType(derived, PolymorphicTypes.TypeId(derived)));
        info.PolymorphismOptions = poly;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
    public static object? Deserialize(string json, Type type) => JsonSerializer.Deserialize(json, type, Options);
    public static string Serialize(object value, Type type) => JsonSerializer.Serialize(value, type, Options);

    /// <summary>Deep copy through JSON. Fine for editor duplication; never use in hot game loops.</summary>
    public static T Clone<T>(T value) where T : notnull =>
        (T)Deserialize(Serialize(value, value.GetType()), value.GetType())!;
}

/// <summary>Finds concrete subclasses of <see cref="PolymorphicAttribute"/> base types by reflection.</summary>
public static class PolymorphicTypes
{
    private static readonly Dictionary<Type, List<Type>> _cache = new();
    private static IReadOnlyList<Assembly>? _cacheSource;

    internal static void Reset() { lock (_cache) { _cache.Clear(); _cacheSource = null; } }

    public static IReadOnlyList<Type> ConcreteSubtypes(Type baseType)
    {
        var source = ChasmJson.Assemblies; // immutable snapshot
        lock (_cache)
        {
            if (!ReferenceEquals(_cacheSource, source)) { _cache.Clear(); _cacheSource = source; }
            if (_cache.TryGetValue(baseType, out var list)) return list;
            list = source
                .SelectMany(SafeTypes)
                .Where(t => !t.IsAbstract && baseType.IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
                .OrderBy(t => TypeId(t), StringComparer.Ordinal)
                .ToList();
            _cache[baseType] = list;
            return list;
        }
    }

    public static string TypeId(Type t) => t.GetCustomAttribute<TypeIdAttribute>()?.Id ?? t.Name;

    internal static IEnumerable<Type> SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }
}
