using System.Text;

namespace HealthTrack.Tests.Services;

/// <summary>Test-only RFC 4180 reader: strips a UTF-8 BOM and returns records of cells, so tests compare data, not raw lines.</summary>
internal static class CsvTestParser
{
    public static List<List<string>> Parse(byte[] bytes)
    {
        var text = new UTF8Encoding(false).GetString(bytes);
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        var records = new List<List<string>>();
        var record = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') { quoted = false; }
                else { cell.Append(c); }
            }
            else if (c == '"') { quoted = true; }
            else if (c == ',') { record.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                record.Add(cell.ToString()); cell.Clear();
                records.Add(record); record = [];
                i++;
            }
            else { cell.Append(c); }
        }

        if (cell.Length > 0 || record.Count > 0)
        {
            record.Add(cell.ToString());
            records.Add(record);
        }

        return records;
    }
}
