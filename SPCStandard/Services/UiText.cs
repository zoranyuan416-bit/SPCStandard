using System.Globalization;
using Microsoft.AspNetCore.Http.Extensions;

namespace SPCStandard.Services;

public static class UiText
{
    public static bool IsEnglish => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";

    public static string Text(string chinese, string english) => IsEnglish ? english : chinese;

    public static string TestMessage(string message) => message switch
    {
        "缺失必测值" => Text(message, "Missing required value"),
        "范围内" => Text(message, "Within limits"),
        "超出上下限" => Text(message, "Outside limits"),
        _ => message
    };

    public static string LanguageUrl(HttpRequest request, string culture)
    {
        var query = new QueryBuilder();
        foreach (var entry in request.Query)
        {
            if (entry.Key.Equals("culture", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("ui-culture", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var value in entry.Value) query.Add(entry.Key, value ?? "");
        }
        query.Add("culture", culture);
        return request.PathBase.Add(request.Path).ToUriComponent() + query.ToQueryString();
    }
}
