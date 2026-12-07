namespace HR_api.Helpers;

// Tuổi nghỉ hưu điều kiện lao động bình thường — Nghị định 135/2020/NĐ-CP (BLLĐ 2019 điều 169):
//   từ 2021 nam 60 tuổi 3 tháng, mỗi năm +3 tháng tới 62 tuổi (2028); nữ 55 tuổi 4 tháng, mỗi năm +4 tháng tới 60 tuổi (2035).
//   Đủ tuổi trước 2021 -> luật cũ 60 / 55.
// Đã đối chiếu file HR "THEO DÕI NGHỈ HƯU (update 14032026)": khớp bảng lộ trình 187/187 dòng, list detail 8334/8340 NV
// (lệch: 3 NV HR ghi tay, 2 NV sinh 29/02 — làm theo HR: tràn sang 01/03 như hàm DATE() của Excel).
public static class RetirementCalc
{
    public record Result(DateTime ReachDate, int AgeMonths, DateTime RetireDate)
    {
        // "61 tuổi 6 tháng" / "62 tuổi"
        public string AgeText => AgeMonths % 12 == 0 ? $"{AgeMonths / 12} tuổi" : $"{AgeMonths / 12} tuổi {AgeMonths % 12} tháng";
    }

    public static Result? Compute(string? sex, DateTime? birth)
    {
        if (birth == null || sex is not ("M" or "F")) return null;
        bool male = sex == "M";
        DateTime b = birth.Value.Date;

        int ageMonths;
        DateTime reach = AddMonthsExcel(b, male ? 720 : 660);
        if (reach.Year < 2021) ageMonths = male ? 720 : 660;
        else
        {
            // Năm đủ tuổi y: tuổi áp dụng theo lộ trình của năm y — lấy năm đầu tiên mà ngày đủ tuổi rơi vào năm đó (hoặc trước)
            for (int y = 2021; ; y++)
            {
                ageMonths = male ? Math.Min(720 + 3 * (y - 2020), 744) : Math.Min(660 + 4 * (y - 2020), 720);
                reach = AddMonthsExcel(b, ageMonths);
                if (reach.Year <= y) break;
            }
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
