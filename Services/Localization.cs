using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace ArchCommander.Services;

/// <summary>
/// Локализация интерфейса. Ключ строки — её русский оригинал, переводы лежат
/// в Assets\i18n.json (язык → ключ → перевод). В XAML используется ресурс Loc
/// (индексатор по ключу): Binding [Ключ] обновляется сам при смене языка,
/// в коде — Localization.T("...") и Localization.F("...", args).
/// </summary>
public sealed class Localization : INotifyPropertyChanged
{
    private static readonly Dictionary<string, Dictionary<string, string>> Translations = new();
    private static Dictionary<string, string> _current = new();

    public static string CurrentLanguage { get; private set; } = "ru";

    public static event EventHandler? LanguageChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Localization()
    {
        LanguageChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    static Localization()
    {
        Load();
    }

    /// <summary>Строка перевода для XAML-биндинга по нормализованному ключу.</summary>
    public string this[string key] => Lookup(key);

    /// <summary>
    /// Безопасный для пути Binding ключ строки: только буквы/цифры/подчёркивания
    /// плюс 8-символьный хеш оригинала (в XAML: Binding [ключ]).
    /// </summary>
    public static string KeyOf(string original)
    {
        var sb = new System.Text.StringBuilder(original.Length + 9);
        bool lastUnderscore = false;

        foreach (char ch in original)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastUnderscore = false;
            }
            else if (!lastUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
        }

        if (sb.Length > 48) sb.Length = 48;
        string prefix = sb.ToString().TrimEnd('_');
        if (prefix.Length == 0) prefix = "s";

        uint hash = 2166136261;
        foreach (char ch in original)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return prefix + "_" + hash.ToString("x8");
    }

    private static string Lookup(string key)
    {
        if (_current.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value)) return value;
        return key;
    }

    /// <summary>Поддерживаемые языки: код и самоназвание.</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
    [
        ("ru", "Русский"),
        ("en", "English"),
        ("zh-Hans", "简体中文"),
        ("es", "Español"),
        ("pt", "Português"),
        ("fr", "Français"),
        ("de", "Deutsch"),
        ("it", "Italiano"),
        ("pl", "Polski"),
        ("tr", "Türkçe"),
        ("ja", "日本語"),
        ("ko", "한국어"),
        ("ar", "العربية"),
        ("hi", "हिन्दी"),
        ("id", "Bahasa Indonesia"),
        ("vi", "Tiếng Việt")
    ];

    private static void Load()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "i18n.json");
            if (!File.Exists(path)) return;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var lang in doc.RootElement.EnumerateObject())
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var item in lang.Value.EnumerateObject())
                {
                    if (item.Value.ValueKind == JsonValueKind.String)
                    {
                        map[item.Name] = item.Value.GetString() ?? string.Empty;
                    }
                }

                Translations[lang.Name] = map;
            }
        }
        catch
        {
            // без файла переводов интерфейс остаётся на русском
        }
    }

    /// <summary>
    /// Определяет язык: явный выбор из настроек, иначе по языку Windows.
    /// Украинский не поддерживается и заменяется на английский.
    /// </summary>
    public static string ResolveLanguage(string? setting)
    {
        if (!string.IsNullOrWhiteSpace(setting) && !string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (code, _) in Languages)
            {
                if (string.Equals(code, setting, StringComparison.OrdinalIgnoreCase)) return code;
            }

            return "en";
        }

        try
        {
            string name = CultureInfo.CurrentUICulture.Name;
            string two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();

            if (two == "uk") return "en";
            if (two == "zh") return "zh-Hans";
            if (two == "pt") return "pt";

            foreach (var (code, _) in Languages)
            {
                if (string.Equals(code, two, StringComparison.OrdinalIgnoreCase)) return code;
            }
        }
        catch
        {
            // язык системы недоступен — английский
        }

        return "en";
    }

    /// <summary>Устанавливает язык интерфейса (код из <see cref="Languages"/> или "auto").</summary>
    public static void SetLanguage(string? setting)
    {
        string code = ResolveLanguage(setting);
        CurrentLanguage = code;
        _current = Translations.TryGetValue(code, out var map)
            ? map
            : new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            var culture = code switch
            {
                "ru" => "ru-RU",
                "en" => "en-US",
                "zh-Hans" => "zh-CN",
                "pt" => "pt-BR",
                _ => code
            };
            var ci = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentCulture = ci;
            CultureInfo.CurrentUICulture = ci;
        }
        catch
        {
            // культура может отсутствовать в системе — не критично
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Перевод по русскому оригиналу; для русского языка возвращается сам оригинал.</summary>
    public static string T(string key)
    {
        if (CurrentLanguage == "ru") return key;
        return Lookup(KeyOf(key));
    }

    /// <summary>Перевод с подстановкой аргументов ({0}, {1}, …).</summary>
    public static string F(string key, params object?[] args)
    {
        string format = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch
        {
            return format;
        }
    }
}
