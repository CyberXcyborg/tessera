using System.Text;

namespace Tessera.Storage;

public static class Csv
{
    public static List<List<string>> Parse(string text)
    {
        // Excel in many countries writes semicolons; the first line shows which separator is in use.
        var first = text.Split('\n')[0];
        char sep = first.Count(c => c == ';') > first.Count(c => c == ',') ? ';' : first.Contains('\t') && !first.Contains(',') ? '\t' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        void EndRow() { row.Add(cell.ToString()); cell.Clear(); if (row.Count > 1 || row[0].Length > 0) rows.Add(row); row = []; }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') EndRow();
            else if (c != '\r' && c != '\uFEFF') cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }

    public static string Write(IEnumerable<IEnumerable<string>> rows) => string.Join("\r\n", rows.Select(r =>
        string.Join(',', r.Select(c => c.AsSpan().IndexOfAny("\",;\r\n\t") >= 0 ? $"\"{c.Replace("\"", "\"\"")}\"" : c)))) + "\r\n";
}
