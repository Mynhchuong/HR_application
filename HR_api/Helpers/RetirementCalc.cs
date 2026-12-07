namespace HR_api.Helpers;

// Tuổi nghỉ hưu điều kiện lao động bình thường — lộ trình theo năm đủ tuổi (HR_RETIREMENT_RULE, HR sửa trên trang
// Theo dõi nghỉ hưu từ 07/12/2026 — luật đổi thì HR tự cập nhật, không phải sửa code).
// Mặc định = Nghị định 135/2020/NĐ-CP (BLLĐ 2019 điều 169): từ 2021 nam 60 tuổi 3 tháng, mỗi năm +3 tháng tới 62 tuổi (2028);
//   nữ 55 tuổi 4 tháng, mỗi năm +4 tháng tới 60 tuổi (2035). Đủ tuổi trước 2021 -> luật cũ 60 / 55 (dòng năm 2020).
// Đã đối chiếu file HR "THEO DÕI NGHỈ HƯU (update 14032026)": khớp bảng lộ trình 187/187 dòng, list detail 8334/8340 NV
// (lệch: 3 NV HR ghi tay, 2 NV sinh 29/02 — làm theo HR: tràn sang 01/03 như hàm DATE() của Excel).
public static class RetirementCalc
{
    public record Result(DateTime ReachDate, int AgeMonths, DateTime RetireDate)
    {
        // "61 tuổi 6 tháng" / "62 tuổi"
        public string AgeText => AgeMonths % 12 == 0 ? $"{AgeMonths / 12} tuổi" : $"{AgeMonths / 12} tuổi {AgeMonths % 12} tháng";
    }

    // Lộ trình 1 giới tính: năm đủ tuổi -> tuổi nghỉ hưu (tháng). Năm trước dòng đầu dùng dòng đầu, sau dòng cuối dùng dòng cuối.
    public sealed class Roadmap
    {
        private readonly SortedDictionary<int, int> _m;
        public Roadmap(IEnumerable<KeyValuePair<int, int>> rows) => _m = new SortedDictionary<int, int>(rows.ToDictionary(x => x.Key, x => x.Value));
        public bool IsEmpty => _m.Count == 0;
        public int FirstYear => _m.Keys.First();
        public int LastYear => _m.Keys.Last();
        public IReadOnlyDictionary<int, int> Rows => _m;
        public int AgeFor(int year)
        {
            int age = _m.First().Value;
            foreach (var (y, a) in _m) { if (y > year) break; age = a; }
            return age;
        }
    }

    public record Rules(Roadmap Male, Roadmap Female);

    // Lộ trình NĐ 135 — dùng khi chưa có bảng HR_RETIREMENT_RULE, và là dữ liệu nạp sẵn cho bảng
    public static readonly Rules Default = new(
        new Roadmap(Enumerable.Range(2020, 9).Select(y => new KeyValuePair<int, int>(y, 720 + 3 * (y - 2020)))),    // 2020: 60t ... 2028: 62t
        new Roadmap(Enumerable.Range(2020, 16).Select(y => new KeyValuePair<int, int>(y, 660 + 4 * (y - 2020)))));  // 2020: 55t ... 2035: 60t

    public static Result? Compute(string? sex, DateTime? birth, Rules? rules = null)
    {
        if (birth == null || sex is not ("M" or "F")) return null;
        rules ??= Default;
        var rm = sex == "M" ? rules.Male : rules.Female;
        if (rm.IsEmpty) rm = sex == "M" ? Default.Male : Default.Female;
        DateTime b = birth.Value.Date;

        // Tuổi áp dụng theo năm đủ tuổi: năm đầu tiên y mà (ngày sinh + tuổi của năm y) rơi vào năm y hoặc trước
        int ageMonths = rm.AgeFor(rm.FirstYear);
        DateTime reach = AddMonthsExcel(b, ageMonths);
        for (int y = rm.FirstYear; reach.Year > y && y < 2300; )
        {
            y++;
            ageMonths = rm.AgeFor(y);
            reach = AddMonthsExcel(b, ageMonths);
        }
        // Thời điểm nghỉ hưu (hưởng lương hưu) = ngày 1 của tháng liền sau tháng đủ tuổi
        var retire = new DateTime(reach.Year, reach.Month, 1).AddMonths(1);
        return new Result(reach, ageMonths, retire);
    }

    // Như DATE(năm, tháng + n, ngày) của Excel: ngày vượt số ngày của tháng thì tràn sang đầu tháng sau (29/02 -> 01/03)
    private static DateTime AddMonthsExcel(DateTime d, int months)
    {
        var first = new DateTime(d.Year, d.Month, 1).AddMonths(months);
        return first.AddDays(d.Day - 1);
    }

    // ECM100.BIRTHDAT dạng yyyyMMdd
    public static DateTime? ParseYmd(string? s)
        => s != null && s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}
