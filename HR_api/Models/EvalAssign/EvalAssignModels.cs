namespace HR_api.Models.EvalAssign;

// Gán / xoá 1 ô (tổ + cấp). EmpCd rỗng = xoá người ở ô đó.
public class EvalAssignSetRequest
{
    public string? DeptCd     { get; set; }
    public string? LineCd     { get; set; }
    public string? WorkCd     { get; set; }
    public string? LevelCd    { get; set; }
    public string? EmpCd      { get; set; }
    public string? ActorEmpCd { get; set; }
}

// 1 dòng Excel = 1 tổ. Ô cấp để trống = xoá người ở cấp đó (yêu cầu 2026-11-26).
public class EvalAssignImportRow
{
    public int     RowNo    { get; set; }
    public string? DeptCd   { get; set; }
    public string? LineCd   { get; set; }
    public string? WorkCd   { get; set; }
    public string? TeamLead { get; set; }
    public string? Sup      { get; set; }
    public string? Deputy   { get; set; }
    public string? Manager  { get; set; }
    public string? Expat    { get; set; }
}

public class EvalAssignImportRequest
{
    public string?                   ActorEmpCd { get; set; }
    public bool                      Commit     { get; set; }   // false = chỉ xem trước, true = ghi DB
    public List<EvalAssignImportRow> Rows       { get; set; } = new();
}
