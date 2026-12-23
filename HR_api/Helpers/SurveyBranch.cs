using HR_api.Models.Survey;

namespace HR_api.Helpers;

// Rẽ nhánh survey (HR 23/12/2026): câu có SHOW_IF_QID chỉ hiện khi câu đó (đứng trước) được chọn 1 trong các
// đáp án SHOW_IF_OPTS. Câu điều kiện bị ẩn thì câu con cũng ẩn (dây chuyền). Dùng chung cho nộp bài + report;
// survey.js có bản JS tương đương (isVisible).
public static class SurveyBranch
{
    public static HashSet<int> ParseIds(string? csv) =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                   .Select(x => int.TryParse(x, out var n) ? n : 0).Where(n => n > 0).ToHashSet();

    /// <param name="pickedOptions">QUESTION_ID → các option id người làm đã chọn</param>
    public static bool IsVisible(SurveyQuestionModel q, IReadOnlyDictionary<int, SurveyQuestionModel> byId,
                                 IReadOnlyDictionary<int, HashSet<int>> pickedOptions, int depth = 0)
    {
        if (q.SHOW_IF_QID is not int pid) return true;
        if (depth > 50 || !byId.TryGetValue(pid, out var parent)) return true;   // điều kiện hỏng → coi như không có
        if (!IsVisible(parent, byId, pickedOptions, depth + 1)) return false;
        var want = ParseIds(q.SHOW_IF_OPTS);
        if (want.Count == 0) return true;
        return pickedOptions.TryGetValue(pid, out var got) && got.Overlaps(want);
    }
}
