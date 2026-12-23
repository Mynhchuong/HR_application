using HR_web.Models.Survey;

namespace HR_web.API.Service;

// Proxy Report + Illiterate + Text answers
public class SurveyReportService
{
    private readonly ApiService _api;
    public SurveyReportService(ApiService api) { _api = api; }

    private class R<T>
    {
        public bool    success { get; set; }
        public T?      data    { get; set; }
        public string? message { get; set; }
    }

    public async Task<SurveyReportOverviewModel?> GetOverviewAsync(int surveyId)
    {
        var r = await _api.GetAsync<R<SurveyReportOverviewModel>>("SurveyAdmin/report", $"id={surveyId}");
        return r?.success == true ? r.data : null;
    }

    public async Task<SurveyReportQuizModel?> GetQuizAsync(int surveyId)
    {
        var r = await _api.GetAsync<R<SurveyReportQuizModel>>("SurveyAdmin/report/quiz", $"id={surveyId}");
        return r?.success == true ? r.data : null;
    }

    public async Task<List<SurveyGroupStatModel>> GetGroupStatsAsync(int surveyId)
    {
        var r = await _api.GetAsync<R<List<SurveyGroupStatModel>>>("SurveyAdmin/report/groups", $"id={surveyId}");
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<List<SurveyReportIlliterateModel>> GetIlliterateAsync(int? surveyId, string? deptcd, string? linecd, string? workcd)
    {
        var qs = new List<string>();
        if (surveyId.HasValue)         qs.Add($"id={surveyId.Value}");
        if (!string.IsNullOrEmpty(deptcd)) qs.Add($"deptcd={Uri.EscapeDataString(deptcd)}");
        if (!string.IsNullOrEmpty(linecd)) qs.Add($"linecd={Uri.EscapeDataString(linecd)}");
        if (!string.IsNullOrEmpty(workcd)) qs.Add($"workcd={Uri.EscapeDataString(workcd)}");
        var r = await _api.GetAsync<R<List<SurveyReportIlliterateModel>>>("SurveyAdmin/report/illiterate", string.Join("&", qs));
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<List<SurveyReportTextAnswerModel>> GetTextAnswersAsync(int questionId, int page, int pageSize)
    {
        var r = await _api.GetAsync<R<List<SurveyReportTextAnswerModel>>>(
            "SurveyAdmin/report/text-answers",
            $"qid={questionId}&page={page}&pageSize={pageSize}");
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<List<SurveyOptionRespondentModel>> GetOptionRespondentsAsync(int optionId)
    {
        var r = await _api.GetAsync<R<List<SurveyOptionRespondentModel>>>(
            "SurveyAdmin/report/option-respondents",
            $"optId={optionId}");
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<SurveyParticipantPageModel> GetParticipantsAsync(
        int surveyId, string? deptcd, string? linecd, string? workcd, string? empcd, string? status, int page, int pageSize)
    {
        var qs = new List<string> { $"id={surveyId}", $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrEmpty(deptcd))  qs.Add($"deptcd={Uri.EscapeDataString(deptcd)}");
        if (!string.IsNullOrEmpty(linecd))  qs.Add($"linecd={Uri.EscapeDataString(linecd)}");
        if (!string.IsNullOrEmpty(workcd))  qs.Add($"workcd={Uri.EscapeDataString(workcd)}");
        if (!string.IsNullOrEmpty(empcd))   qs.Add($"empcd={Uri.EscapeDataString(empcd)}");
        if (!string.IsNullOrEmpty(status))  qs.Add($"status={Uri.EscapeDataString(status)}");
        var r = await _api.GetAsync<R<SurveyParticipantPageModel>>("SurveyAdmin/participants", string.Join("&", qs));
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<SurveyParticipantDetailModel?> GetParticipantAnswersAsync(int surveyId, string empcd)
    {
        var r = await _api.GetAsync<R<SurveyParticipantDetailModel>>(
            "SurveyAdmin/participant-answers",
            $"surveyId={surveyId}&empcd={Uri.EscapeDataString(empcd)}");
        return r?.success == true ? r.data : null;
    }

    public async Task<List<SurveyFullAnswerRecordModel>> GetAllAnswersAsync(int surveyId)
    {
        var r = await _api.GetAsync<R<List<SurveyFullAnswerRecordModel>>>("SurveyAdmin/report/all-answers", $"id={surveyId}");
        return r?.success == true ? r.data ?? new() : new();
    }

    public async Task<List<SurveyPersonalDataUpdateModel>> GetPersonalDataUpdatesAsync(int surveyId)
    {
        var r = await _api.GetAsync<R<List<SurveyPersonalDataUpdateModel>>>("SurveyAdmin/report/personal-data-updates", $"id={surveyId}");
        return r?.success == true ? r.data ?? new() : new();
    }
}
