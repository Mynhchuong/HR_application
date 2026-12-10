using HR_api.Data;
using HR_api.Models.Training;
using Oracle.ManagedDataAccess.Client;
using System.Text.RegularExpressions;

namespace HR_api.Helpers;

// Đảo thứ tự câu hỏi / đáp án khi học viên làm bài — chống nhắc nhau "câu 5 chọn B" (10/12/2026).
// 1 công tắc chung cho MỌI bài thi (HR bật/tắt ở Quản lý Đào tạo), mặc định BẬT, áp cả đề cũ.
// Thứ tự cố định theo từng lượt thi (tính từ ATTEMPT_ID + ID câu/đáp án): tải lại trang, mất mạng vào lại,
// đổi máy vẫn y thứ tự cũ — không cần lưu thứ tự vào DB. Chấm điểm theo ID đáp án nên không ảnh hưởng.
// Lưu cài đặt ở HR_TRAINING_SETTING (Scripts/create_training_setting.sql); chưa có bảng = coi như BẬT.
public static class TrainingShuffle
{
    public const string KeyQuestions = "TEST_SHUFFLE_QUESTIONS";
    public const string KeyOptions   = "TEST_SHUFFLE_OPTIONS";
    public const string NoTable = "Chưa tạo bảng cài đặt Đào tạo — nhờ IT chạy HR_api/Scripts/create_training_setting.sql";

    private static (bool Q, bool O, DateTime At)? _cache;

    public static async Task<(bool Questions, bool Options, bool TableReady)> GetAsync(OracleService db, bool fresh = false)
    {
        if (!fresh && _cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(1)) return (c.Q, c.O, true);
        try
        {
            var rows = await db.ExecuteQueryAsync(
                "SELECT SETTING_KEY, SETTING_VALUE FROM HRMS.HR_TRAINING_SETTING WHERE SETTING_KEY IN (:KQ, :KO)",
                r => (Key: r["SETTING_KEY"].ToString()!, Val: r["SETTING_VALUE"] == DBNull.Value ? null : r["SETTING_VALUE"].ToString()),
                new OracleParameter("KQ", KeyQuestions), new OracleParameter("KO", KeyOptions));
            bool On(string k) => rows.FirstOrDefault(x => x.Key == k).Val != "0";   // chưa có dòng = bật
            _cache = (On(KeyQuestions), On(KeyOptions), DateTime.UtcNow);
            return (_cache.Value.Q, _cache.Value.O, true);
        }
        catch (OracleException ex) when (ex.Number == 942) { return (true, true, false); }
    }

    public static async Task<string?> SaveAsync(OracleService db, bool questions, bool options, string? actor)
    {
        try
        {
            foreach (var (k, v) in new[] { (KeyQuestions, questions), (KeyOptions, options) })
                await db.ExecuteNonQueryAsync(@"
                    MERGE INTO HRMS.HR_TRAINING_SETTING T
                    USING (SELECT :K AS K FROM DUAL) S ON (T.SETTING_KEY = S.K)
                    WHEN MATCHED THEN UPDATE SET SETTING_VALUE = :V, UPDT_ID = :U, UPDT_DT = SYSDATE
                    WHEN NOT MATCHED THEN INSERT (SETTING_KEY, SETTING_VALUE, UPDT_ID, UPDT_DT) VALUES (S.K, :V, :U, SYSDATE)",
                    new OracleParameter("K", k), new OracleParameter("V", v ? "1" : "0"),
                    new OracleParameter("U", (object?)actor ?? DBNull.Value));
            _cache = null;
            return null;
        }
        catch (OracleException ex) when (ex.Number == 942) { return NoTable; }
    }

    // Đáp án nhắc tới vị trí / đáp án khác ("Cả A và B", "Tất cả các ý trên"...) -> câu đó GIỮ thứ tự đáp án gốc
    private static readonly Regex PositionalOption = new(
        @"tất cả|cả hai|cả 2|\bcả\s+[a-d]\b|(ý|đáp án|câu|phương án)\s+(ở\s+)?trên|đều đúng|đều sai|không có (ý|đáp án|câu) nào|\b[a-d]\s*(và|,|&)\s*[a-d]\b|all of the above|none of the above|\bboth\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static void Apply(List<TestQuestionModel> qs, int attemptId, bool shuffleQuestions, bool shuffleOptions)
    {
        if (shuffleOptions)
            foreach (var q in qs)
            {
                if (q.QUESTION_TYPE == "YESNO" || q.OPTIONS == null || q.OPTIONS.Count < 2) continue;
                if (q.OPTIONS.Any(o => PositionalOption.IsMatch(o.OPTION_TEXT ?? ""))) continue;
                q.OPTIONS = q.OPTIONS.OrderBy(o => Mix(attemptId, o.ID ?? 0)).ToList();
            }
        if (shuffleQuestions && qs.Count > 1)
        {
            var sorted = qs.OrderBy(q => Mix(attemptId, q.ID ?? 0)).ToList();
            qs.Clear();
            qs.AddRange(sorted);
        }
    }

    // Băm ổn định (trộn kiểu murmur3, 2 vòng) — không dùng System.Random để thứ tự không đổi giữa các bản .NET
    private static uint Mix(int a, int b)
    {
        unchecked
        {
            uint x = Fmix((uint)a * 0x9E3779B9u + 0x7F4A7C15u);
            x = Fmix(x ^ ((uint)b * 0x85EBCA6Bu + 0xC2B2AE35u));
            return x;
        }
    }

    private static uint Fmix(uint h)
    {
        unchecked
        {
            h ^= h >> 16; h *= 0x85EBCA6Bu;
            h ^= h >> 13; h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return h;
        }
    }
}
