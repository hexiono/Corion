using System.IO;
using System.Text;

namespace Corion.Shell;

/// <summary>
/// Reads a password CSV exported by Edge, Brave, Chrome, Opera, Vivaldi or Firefox. Same rules as
/// Corion-5.0-Beta-Additions/BrowserImport.ReadLoginCsv; keep one when both land.
/// </summary>
internal static class LoginCsv
{
    internal sealed record Row(string Origin, string Username, string Password);

    internal static (List<Row> Rows, int Skipped) Read(string path)
    {
        if (new FileInfo(path).Length > 10 * 1024 * 1024) throw new InvalidDataException("The password file is too large.");
        return Parse(File.ReadAllText(path, new UTF8Encoding(false, true)));
    }

    internal static (List<Row> Rows, int Skipped) Parse(string text)
    {
        var records = Records(text);
        if (records.Count == 0) throw new InvalidDataException("The file is empty.");
        var header = records[0].Select(cell => cell.Trim().ToLowerInvariant()).ToArray();
        int Column(params string[] names) => Array.FindIndex(header, cell => names.Contains(cell));
        var url = Column("url", "origin", "login_uri", "website", "origin_url");
        var user = Column("username", "login", "login_username", "user", "email");
        var password = Column("password", "login_password");
        if (url < 0 || user < 0 || password < 0)
            throw new InvalidDataException("This is not a browser password export. It needs url, username and password columns.");
        var rows = new List<Row>();
        var skipped = 0;
        foreach (var record in records.Skip(1))
        {
            if (record.Length <= Math.Max(url, Math.Max(user, password))) { if (record.Any(cell => cell.Length > 0)) skipped++; continue; }
            var origin = LoginVault.Origin(record[url].Trim());
            var name = record[user].Trim();
            var secret = record[password];
            if (origin is null || name.Length is 0 or > 512 || secret.Length is 0 or > 4096 || name.Any(char.IsControl) || secret.Contains('\0')) { skipped++; continue; }
            rows.Add(new Row(origin, name, secret));
        }
        return (rows, skipped);
    }

    private static List<string[]> Records(string text)
    {
        var records = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
                continue;
            }
            if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(field.ToString()); field.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                fields.Add(field.ToString()); field.Clear();
                if (fields.Count > 1 || fields[0].Length > 0) records.Add(fields.ToArray());
                fields.Clear();
                if (records.Count > 5000) throw new InvalidDataException("The password file has too many rows.");
            }
            else field.Append(c);
        }
        if (field.Length > 0 || fields.Count > 0) { fields.Add(field.ToString()); records.Add(fields.ToArray()); }
        return records;
    }
}
