using System.Globalization;
using System.Text.Json;

namespace Eros.Web.Infrastructure;

/// <summary>Server clock. Can be shifted in non-production environments through /api/v1/dev/clock.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
    DateTime LocalNow { get; }
    DateOnly Today { get; }
    TimeZoneInfo Zone { get; }
    DateTime ToLocal(DateTime utc);
    DateTime StartOfLocalDayUtc(DateOnly date);
    void Set(DateTime? nowUtc);
    bool IsOverridden { get; }
}

public sealed class SystemClock : IClock
{
    private TimeSpan _offset = TimeSpan.Zero;

    public SystemClock()
    {
        try { Zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"); }
        catch (TimeZoneNotFoundException) { Zone = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time"); }
    }

    public TimeZoneInfo Zone { get; }
    public DateTime UtcNow => DateTime.UtcNow + _offset;
    public DateTime LocalNow => ToLocal(UtcNow);
    public DateOnly Today => DateOnly.FromDateTime(LocalNow);
    public bool IsOverridden => _offset != TimeSpan.Zero;

    public DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    public DateTime StartOfLocalDayUtc(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Zone);

    /// <summary>Shift the clock so that "now" equals <paramref name="nowUtc"/>; null restores real time. Time keeps flowing.</summary>
    public void Set(DateTime? nowUtc) => _offset = nowUtc.HasValue ? nowUtc.Value.ToUniversalTime() - DateTime.UtcNow : TimeSpan.Zero;
}

/// <summary>A message argument that is itself a translation key, resolved in the reader's language.</summary>
public sealed record LocKey(string Key);

public sealed record FieldError(string Field, string Code, IReadOnlyDictionary<string, object?>? Args = null);

/// <summary>Business / validation / authorization failure. Messages are resolved per reader language at presentation time.</summary>
public class AppException(string code, int status, string messageKey, IReadOnlyDictionary<string, object?>? args = null,
    IReadOnlyList<FieldError>? details = null) : Exception(messageKey)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public string MessageKey { get; } = messageKey;
    public IReadOnlyDictionary<string, object?>? Args { get; } = args;
    public IReadOnlyList<FieldError> Details { get; } = details ?? [];

    public static AppException Validation(IReadOnlyList<FieldError> errors) =>
        new("VALIDATION_ERROR", 422, "err.validation", null, errors);

    public static AppException Field(string field, string key, params (string, object?)[] args) =>
        Validation([new FieldError(field, key, A(args))]);

    public static AppException Rule(string key, params (string, object?)[] args) =>
        new("BUSINESS_RULE", 422, key, A(args));

    public static AppException Forbidden() => new("FORBIDDEN", 403, "MSG-21");
    public static AppException NotFound() => new("NOT_FOUND", 404, "err.notFound");
    public static AppException Stale() => new("STALE_VERSION", 409, "MSG-22");
    public static AppException Conflict(string key) => new("CONFLICT", 409, key);
    public static AppException InvalidTransition() => new("INVALID_TRANSITION", 422, "err.invalidTransition");

    public static IReadOnlyDictionary<string, object?>? A(params (string, object?)[] args) =>
        args.Length == 0 ? null : args.ToDictionary(a => a.Item1, a => a.Item2);
}

/// <summary>Thrown when the user's session ended (idle timeout, sign-out elsewhere, account deactivated).</summary>
public sealed class SessionExpiredException(bool idle) : Exception("Session expired")
{
    public bool Idle { get; } = idle;
}

/// <summary>Loads Localization/{lang}.json once.</summary>
public sealed class Translations
{
    private readonly Dictionary<string, Dictionary<string, string>> _byLang = new();

    public Translations(string folder)
    {
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            var lang = Path.GetFileNameWithoutExtension(file);
            _byLang[lang] = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
        }
    }

    public IReadOnlyCollection<string> Keys(string lang) => _byLang.TryGetValue(lang, out var d) ? d.Keys : [];

    public string Get(string lang, string key) =>
        _byLang.TryGetValue(lang, out var d) && d.TryGetValue(key, out var v) ? v
        : _byLang.TryGetValue("en", out var en) && en.TryGetValue(key, out var ev) ? ev
        : key;
}

/// <summary>Per-user (per circuit / per request) localizer and formatter.</summary>
public sealed class Loc(Translations translations, IClock clock)
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string Lang { get; private set; } = "en";
    public bool IsRtl => Lang == "ar";
    public string Dir => IsRtl ? "rtl" : "ltr";
    public event Action? Changed;

    public void SetLanguage(string lang)
    {
        lang = lang == "ar" ? "ar" : "en";
        if (lang == Lang) return;
        Lang = lang;
        Changed?.Invoke();
    }

    public void Init(string? lang) => Lang = lang == "ar" ? "ar" : "en";

    public string this[string key] => translations.Get(Lang, key);

    public string T(string key, params (string, object?)[] args) => T(key, AppException.A(args));

    public string T(string key, IReadOnlyDictionary<string, object?>? args)
    {
        var text = translations.Get(Lang, key);
        if (args is null) return text;
        foreach (var (name, value) in args)
            text = text.Replace("{" + name + "}", FormatArg(value));
        return text;
    }

    public string Message(AppException ex) => T(ex.MessageKey, ex.Args);
    public string Message(FieldError e) => T(e.Code, e.Args);

    private string FormatArg(object? v) => v switch
    {
        null => "",
        LocKey k => this[k.Key],
        decimal d => Number(d),
        DateOnly d => Date(d),
        IFormattable f => f.ToString(null, Inv),
        _ => v.ToString() ?? ""
    };

    public string Number(decimal d) => d % 1 == 0 ? d.ToString("0", Inv) : d.ToString("0.0#", Inv);
    public string Money(decimal d) => IsRtl ? $"{d.ToString("#,##0.00", Inv)} ج.م" : $"EGP {d.ToString("#,##0.00", Inv)}";
    public string Date(DateOnly? d) => d?.ToString("dd/MM/yyyy", Inv) ?? "";
    public string Date(DateTime? utc) => utc.HasValue ? clock.ToLocal(utc.Value).ToString("dd/MM/yyyy", Inv) : "";
    public string DateTime(DateTime? utc) => utc.HasValue ? clock.ToLocal(utc.Value).ToString("dd/MM/yyyy HH:mm", Inv) : "";

    public string E<TEnum>(TEnum value) where TEnum : struct, Enum => this[$"{typeof(TEnum).Name}.{value}"];
    public string E<TEnum>(TEnum? value) where TEnum : struct, Enum => value.HasValue ? E(value.Value) : "";
}
