namespace HR_web.Models.Guide;

public class GuideModel
{
    public int ID { get; set; }
    public string? CATEGORY { get; set; }
    public string TITLE { get; set; } = string.Empty;
    public string? CONTENT { get; set; }
    public string IS_VIDEO { get; set; } = "N";
    public int DISPLAY_ORDER { get; set; }
    public int IS_ACTIVE { get; set; }
    public string? INST_ID { get; set; }
    public DateTime? INST_DT { get; set; }
    public string? UPDT_ID { get; set; }
    public DateTime? UPDT_DT { get; set; }
    public string? UPDT_FULL_NAME { get; set; }
    /// <summary>Bài hướng dẫn nằm trong code (wwwroot/guides/&lt;slug&gt;, Helpers/CodeGuides) — có giá trị thì link sang /Guide/Doc/slug.</summary>
    public string? DocSlug { get; set; }
    /// <summary>Icon 3D của bài trong code (guide.json "icon", key ở wwwroot/assets/icons/3d) — trống thì dùng icon sách/video.</summary>
    public string? Icon { get; set; }
    /// <summary>Bài chỉ dành cho vai trò riêng (guide.json roles không có Worker / "*") — nhóm của nó lên đầu /Guide cho người có vai trò đó.</summary>
    public bool ForRole { get; set; }
    /// <summary>Số bước hình của bài trong code (0 = không có) — hiện ở danh sách /Guide.</summary>
    public int Steps { get; set; }
}

public class SaveGuideRequest
{
    public int? ID { get; set; }
    public string? CATEGORY { get; set; }
    public string TITLE { get; set; } = string.Empty;
    public string? CONTENT { get; set; }
    public int DISPLAY_ORDER { get; set; }
    public int IS_ACTIVE { get; set; } = 1;
    public string? LOGIN_USER { get; set; }
}
