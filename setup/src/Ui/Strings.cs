using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Windows;

namespace CorionSetup;

/// <summary>
/// Setup text in English, Bosanski, Deutsch and Español (lang/*.json, embedded).
/// Every string is also an application resource "s.&lt;key&gt;", so XAML uses
/// {DynamicResource s.key} and switches language instantly.
/// </summary>
public static class Strings
{
    public static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"), ("bs", "Bosanski"), ("de", "Deutsch"), ("es", "Español"),
    };

    private static Dictionary<string, string> _english = new();
    private static Dictionary<string, string> _current = new();

    public static string Code { get; private set; } = "en";

    public static string NameOf(string code)
    {
        foreach (var l in Languages) if (l.Code == code) return l.Name;
        return "English";
    }

    /// <summary>Windows display language, mapped to one Corion has (Croatian and Serbian read Bosnian fine).</summary>
    public static string FromWindows()
    {
        var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return two switch { "bs" or "hr" or "sr" => "bs", "de" => "de", "es" => "es", _ => "en" };
    }

    public static void Use(string code)
    {
        if (_english.Count == 0) _english = Load("en");
        Code = code is "bs" or "de" or "es" ? code : "en";
        _current = Code == "en" ? _english : Load(Code);
        var resources = Application.Current.Resources;
        foreach (var pair in _english)
        {
            resources["s." + pair.Key] = _current.TryGetValue(pair.Key, out var text) ? text : pair.Value;
        }
    }

    public static string T(string key, params object[] args)
    {
        if (!_current.TryGetValue(key, out var text) && !_english.TryGetValue(key, out text)) text = key;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    private static Dictionary<string, string> Load(string code)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CorionSetup.lang." + code + ".json");
        if (stream == null) return new Dictionary<string, string>();
        var serializer = new DataContractJsonSerializer(typeof(Dictionary<string, string>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        return (Dictionary<string, string>)serializer.ReadObject(stream);
    }
}
