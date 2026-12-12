using System.Text;
using System.Text.RegularExpressions;
using HR_api.Data;
using Oracle.ManagedDataAccess.Client;

namespace HR_api.Helpers;

// Dùng chung cho Bản tin (12/12/2026 — rà lỗi):
//  - IsEmpty: bài chỉ có 1 ảnh / bảng / đường kẻ vẫn là CÓ nội dung (trước đây xoá hết thẻ -> poster bị coi là rỗng).
//  - Sanitize: nội dung render bằng Html.Raw cho mọi NV -> bỏ <script>/<iframe>/<object>/<embed>/<style>, thuộc tính on*=,
//    và href/src kiểu javascript:/vbscript:/data:text. Editor TipTap không sinh ra mấy thứ này, nên bài bình thường không đổi.
//  - ReadClobAsync: đọc TRỌN NCLOB (Oracle 10g phải cắt khúc DBMS_LOB.SUBSTR 2000; số khúc theo GETLENGTH).
public static class BulletinHtml
{
    public static bool IsEmpty(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return true;
        if (Regex.IsMatch(html, @"<(img|table|hr|video|iframe)\b", RegexOptions.IgnoreCase)) return false;
        var text = Regex.Replace(html, "<[^>]*>", "").Replace("&nbsp;", " ").Replace(" ", " ");
        return string.IsNullOrWhiteSpace(text);
    }

    private static readonly Regex BadBlock = new(@"<(script|iframe|object|embed|style)\b[^>]*>.*?</\1\s*>|<(script|iframe|object|embed|style|link|meta)\b[^>]*/?>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex OnAttr = new(@"\s+on[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BadUrl = new(@"(\s(?:href|src|xlink:href|action|formaction)\s*=\s*)(""|')?\s*(?:javascript|vbscript|data:text)[^""'\s>]*(""|')?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Sanitize(string? html)
    {
        if (string.IsNullOrEmpty(html)) return html ?? "";
        var s = BadBlock.Replace(html, "");
        s = OnAttr.Replace(s, "");
        s = BadUrl.Replace(s, "$1\"#\"");
        return s;
    }

    public static async Task<string?> ReadClobAsync(OracleService db, string table, string col, string where, OracleParameter key)
    {
        OracleParameter K() => new(key.ParameterName, key.Value);
        var len = (await db.ExecuteQueryAsync($"SELECT NVL(DBMS_LOB.GETLENGTH({col}), -1) AS L FROM HRMS.{table} WHERE {where}",
            r => Convert.ToInt64(r["L"]), K())).FirstOrDefault(-1);
        if (len < 0) return null;
        if (len == 0) return "";
        const int CHUNK = 2000, PER_QUERY = 10;
        var sb = new StringBuilder((int)Math.Min(len, int.MaxValue));
        for (long off = 1; off <= len; off += CHUNK * PER_QUERY)
        {
            var cols = string.Join(", ", Enumerable.Range(0, PER_QUERY).Select(i => $"DBMS_LOB.SUBSTR({col}, {CHUNK}, {off + (long)i * CHUNK}) AS P{i}"));
            var parts = (await db.ExecuteQueryAsync($"SELECT {cols} FROM HRMS.{table} WHERE {where}",
                r => Enumerable.Range(0, PER_QUERY).Select(i => r["P" + i] == DBNull.Value ? "" : r["P" + i]?.ToString() ?? "").ToArray(), K()))
                .FirstOrDefault() ?? Array.Empty<string>();
            foreach (var part in parts) sb.Append(part);
        }
        return sb.ToString();
    }
}
