using HR_web.Models;
using HR_web.Models.Account;

namespace HR_web.Helpers;

public static class SideMenuBuilder
{
    // Menu đánh giá HĐ (tái ký/thử việc) — go-live 10/12/2026, bỏ cờ MenuEnabled 11/12/2026: luôn hiện.
    public static bool EvalMenuOn { get; set; } = true;

    // Sơ đồ tổ chức (12/12/2026): công nhân thấy menu khi HR bật công tắc (OrgChartService.RefreshWorkerFlagAsync cập nhật)
    public static bool OrgWorkerOn { get; set; }

    public static List<SideMenuItem> Build(UserInfoModel? user, bool isMobileApp = false, bool isActiveTeacher = false, bool isWorkerEvaluator = false)
    {
        if (user == null) return new List<SideMenuItem>();

        bool isAdmin         = !isMobileApp && user.RoleName == "Admin";
        bool isClerk         = user.RoleName == "Clerk";
        bool isHR            = !isMobileApp && user.HasRole("HR");        // role chính HOẶC role dept (HR_USERS.DEPT_ROLE_ID)
        bool isSupervisor    = user.RoleName == "Supervisor";
        bool isDeputyManager = user.RoleName == "DeputyManager";
        bool isManager       = user.RoleName == "Manager";
        bool isExpat         = user.RoleName == "Expat";
        bool isCanteen       = !isMobileApp && user.RoleName == "Canteen";
        bool isCSR           = user.HasRole("CSR");                       // role chính HOẶC role dept
        bool isGA            = user.HasRole("GA");                        // role phòng ban GA (hội thoại được CSR giao)
        bool isCongDoan      = user.HasRole("Công đoàn");                 // role phòng ban Công đoàn — như GA (2026-12-01)
        bool isLean          = user.HasRole("Lean");                      // role phòng ban Lean (Bản tin + khóa học)

        var all = new List<SideMenuItem>
        {
            // Trang chủ = 1 mục bấm thẳng (22/12/2026: trước là nhóm, phải mở ra rồi bấm "Tổng quan" — trang dùng nhiều nhất tốn 2 chạm)
            new SideMenuItem
            {
                Id = "HomeLink",
                Title = "Trang chủ",
                Icon = "home",
                Url = "~/Home/Index",
                VisibleWhen = () => !isExpat && !isCanteen,
            },
            new SideMenuItem
            {
                Id = "Utility",
                Title = "Tiện ích",
                Icon = "apps",
                VisibleWhen = () => !isExpat && !isCanteen,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Thực đơn",   Url = "~/Menu/Today",    Icon = "restaurant"  },
                    new SideMenuItem { Title = "Bản tin",            Url = "~/Bulletin/Index",       Icon = "campaign"      },
                    new SideMenuItem { Title = "Quy định công ty",   Url = "~/Policy/Index",         Icon = "policy"        },
                    new SideMenuItem { Title = "Hướng dẫn sử dụng", Url = "~/Guide/Index",          Icon = "menu_book"     },
                    new SideMenuItem { Title = "Quét/Tra cứu thông tin NV", Url = "~/Directory/Index", Icon = "qr_code_scanner" },
                }
            },
            new SideMenuItem
            {
                Id = "Worker",
                Title = "Cá nhân",
                Icon = "person",
                VisibleWhen = () => !isExpat && !isCanteen,
                Children = new List<SideMenuItem>
                {
                    //new SideMenuItem { Title = "Lịch cá nhân",        Url = "~/Calendar/MyCalendar",     Icon = "calendar_month" },
                    // Gom cụm theo màu giống menu HR/Admin (2026-11-02) — "Cá nhân" đang là mục nhiều
                    // chức năng nhất của NV thường (8 mục), dễ nhầm lẫn nếu để rời rạc không phân nhóm.
                    new SideMenuItem { Title = "Xác nhận Tăng ca",   Url = "~/OT/OtConfirmForm",                Icon = "fact_check",   BadgeId = "sideOtBadge",  Group = "attendance" },
                    new SideMenuItem { Title = "Xác nhận chấm công", Url = "~/AttendanceConfirm/WorkerForm",    Icon = "schedule",     BadgeId = "sideAttBadge", Group = "attendance" },
                   // new SideMenuItem { Title = "Xác nhận nhận quà",  Url = "~/Gift/MyGifts",                     Icon = "card_giftcard", BadgeId = "sideGiftBadge" },

                    new SideMenuItem { Title = "Đăng ký ra vào cổng", Url = "~/GatePass/GpMyRequests",           Icon = "door_front",   Group = "leave" },
                    new SideMenuItem { Title = "Đơn nghỉ phép",       Url = "~/Leave/LeaveMyRequests",           Icon = "event_busy",   Group = "leave" },

                    new SideMenuItem { Title = "Đào tạo cá nhân",     Url = "~/Training/Index",                  Icon = "school",             Group = "training" },
                    new SideMenuItem { Title = "Kaizen",              Url = "~/Kaizen/Index",                    Icon = "tips_and_updates",   Group = "training" },
                    // Công nhân được HR gán chấm đánh giá HĐ (25/12/2026) — quản lý / Expat thấy ở nhóm của họ
                    new SideMenuItem { Title = "Đánh giá nhân viên",  Url = "~/EvalReview/Index",                Icon = "fact_check",   BadgeId = "sideEvalBadge", VisibleWhen = () => EvalMenuOn && isWorkerEvaluator && user.RoleName == "Worker" },

                    new SideMenuItem { Title = "Phiếu lương",         Url = "~/Payslip/Index",                   Icon = "payments"      },
                    new SideMenuItem { Title = "Sơ đồ tổ chức",       Url = "~/OrgChart/Index",                  Icon = "account_tree", VisibleWhen = () => OrgWorkerOn && !isClerk && !isSupervisor && !isDeputyManager && !isManager && !isExpat && !isHR && !isAdmin },
                    // "AI SAMHO - CSR" đã gộp vào trong Hộp thư phản ánh (yêu cầu 2026-09-16, gọn menu) —
                    // bỏ mục menu riêng, lối tắt AI giờ nằm ngay trong trang EmployeeInquiry/Index.
                    new SideMenuItem { Title = "Hộp thư phản ánh",             Url = "~/EmployeeInquiry/Index",           Icon = "forum",        BadgeId = "sideInqBadge" },
                }
            },

            // Bảo trì — báo máy sản xuất bị hư (TPM). Đa số người dùng là công nhân; HR/Expat không dùng
            // (Expat vốn không thấy nhóm "Cá nhân"/"Trang chủ", HR bị chặn ở đây + HR_web + HR_api). Tách khỏi
            // "Cá nhân" theo yêu cầu 2026-10-27.
            new SideMenuItem
            {
                Id = "Maintenance",
                Title = "Bảo trì",
                Icon = "build",
                // TpmBlocked: phòng ban OFFICE STAFF (khối văn phòng). Công nhân bảo trì (TpmMaintenance) luôn thấy nhóm này.
                VisibleWhen = () => user.TpmMaintenance || (!isExpat && !isCanteen && !user.HasRole("HR") && !user.TpmBlocked),
                Children = new List<SideMenuItem>
                {
                    // Bảo trì dùng 3 mục như PDA: quét máy (xem + xử lý phiếu của máy), danh sách báo hư, chuyển vị trí.
                    new SideMenuItem { Title = "Quét máy",           Url = "~/Tpm/MachineInfo",  Icon = "qr_code_scanner", VisibleWhen = () => user.TpmMaintenance },
                    new SideMenuItem { Title = "Danh sách báo hư",   Url = "~/Tpm/Maintenance",  Icon = "build_circle",    VisibleWhen = () => user.TpmMaintenance },
                    new SideMenuItem { Title = "Chuyển vị trí máy",  Url = "~/Tpm/Transfer",     Icon = "move_location",   VisibleWhen = () => user.TpmMaintenance },
                    // Công nhân sản xuất: báo máy hư + xem lịch sử (bảo trì không cần — xử lý phiếu ở các mục trên)
                    new SideMenuItem { Title = "Báo máy sản xuất", Url = "~/Tpm/Scan",    Icon = "qr_code_scanner", VisibleWhen = () => !user.TpmMaintenance },
                    new SideMenuItem { Title = "Lịch sử báo máy",  Url = "~/Tpm/History", Icon = "history",         VisibleWhen = () => !user.TpmMaintenance },
                }
            },

            new SideMenuItem
            {
                Id = "Expat",
                Title = "Expat",
                TitleKo = "주재원",
                Icon = "manage_accounts",
                VisibleWhen = () => isExpat,
                // Gom cụm theo màu giống menu HR/CSR (yêu cầu 2026-11-06, Expat trước đó là 1 list
                // phẳng không phân nhóm, khó lướt mắt) — ưu tiên các mục duyệt/xử lý lên đầu, mục
                // tra cứu/tham khảo xuống cuối.
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Home", TitleKo = "홈", Url = "~/Home/Index", Icon = "home" },

                    new SideMenuItem { Title = "OT List",            TitleKo = "연장근무 목록",     Url = "~/OT/OtListForExpat",               Icon = "view_list",       Group = "attendance", BadgeId = "sideMgrOtBadge" },
                    new SideMenuItem { Title = "Attendance Confirm", TitleKo = "근태 확인",         Url = "~/AttendanceConfirm/IndexForExpat", Icon = "schedule",        Group = "attendance", BadgeId = "sideMgrAttBadge" },
                    new SideMenuItem { Title = "Gate Pass Approval", TitleKo = "출입증 승인",       Url = "~/GatePass/GpListForExpat",         Icon = "door_front",      Group = "attendance", BadgeId = "sideMgrGpBadge" },

                    new SideMenuItem { Title = "Leave Approval",         TitleKo = "휴가 승인",     Url = "~/Leave/LeaveApprovalForExpat",  Icon = "event_available", Group = "leave", BadgeId = "sideMgrLeaveBadge" },
                    new SideMenuItem { Title = "Leave & Gate Calendar",  TitleKo = "휴가·출입 일정", Url = "~/Leave/TeamCalendarForExpat",   Icon = "calendar_month",  Group = "leave" },

                    new SideMenuItem { Title = "Employee Evaluation",       TitleKo = "직원 평가",  Url = "~/EvalReview/Index",        Icon = "fact_check",       Group = "leave", BadgeId = "sideEvalBadge", VisibleWhen = () => EvalMenuOn },   // ẩn trên production tới khi xong (EmpEval:MenuEnabled)
                    new SideMenuItem { Title = "My Team",                   TitleKo = "우리 팀",    Url = "~/Employee/MyTeamForExpat", Icon = "groups",           Group = "system" },
                    new SideMenuItem { Title = "Org Chart",                 TitleKo = "조직도",     Url = "~/OrgChart/Index",          Icon = "account_tree",     Group = "system" },
                    new SideMenuItem { Title = "Scan / Check Employee Info", TitleKo = "직원 정보 조회", Url = "~/Directory/Index",        Icon = "qr_code_scanner",  Group = "system" },
                    // Hộp thư cho Expat (GM yêu cầu 05/12/2026) — cùng luồng công nhân, trang Anh/Hàn ở Views/Expat/Inquiry*
                    new SideMenuItem { Title = "Inbox",                     TitleKo = "문의함",     Url = "~/EmployeeInquiry/Index",   Icon = "forum",             Group = "system" },
                    new SideMenuItem { Title = "Bulletin",                  TitleKo = "공지사항",   Url = "~/Bulletin/Index",          Icon = "campaign",          Group = "system" },
                    new SideMenuItem { Title = "User Guide",                TitleKo = "사용 안내",  Url = "~/Guide/Index",             Icon = "menu_book",         Group = "system" },

                    new SideMenuItem { Title = "Kaizen", TitleKo = "카이젠", Url = "~/Kaizen/Index", Icon = "tips_and_updates", Group = "training" },
                }
            },

            new SideMenuItem
            {
                Id = "Clerk",
                Title = "Thư ký",
                Icon = "assignment",
                VisibleWhen = () => isClerk,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Danh sách Tăng ca",    Url = "~/OT/OtListForClerk",          Icon = "view_list"     },
                    new SideMenuItem { Title = "Xác nhận chấm công",   Url = "~/AttendanceConfirm/Index",    Icon = "schedule"       },
                    // Thư ký CHỈ xem báo cáo + nhắc công nhân lãnh quà — không có quyền tạo danh mục/
                    // đợt quà/import/đánh dấu đã phát như HR (chốt 2026-09-19).
                    new SideMenuItem { Title = "Báo cáo Quà",          Url = "~/GiftAdmin/Report",           Icon = "bar_chart"     },
                    new SideMenuItem { Title = "Theo dõi ra vào cổng", Url = "~/GatePass/GpListForClerk",   Icon = "door_front"    },
                    new SideMenuItem { Title = "Danh sách Nghỉ Phép",  Url = "~/Leave/LeaveListForClerk",   Icon = "event_busy"    },
                    new SideMenuItem { Title = "Lịch nghỉ & Cổng",    Url = "~/Leave/TeamCalendar",         Icon = "calendar_month" },
                    new SideMenuItem { Title = "DS nhân viên",          Url = "~/Employee/MyTeam",           Icon = "groups"         },
                    new SideMenuItem { Title = "Sơ đồ tổ chức",        Url = "~/OrgChart/Index",            Icon = "account_tree"   },
                    new SideMenuItem { Title = "Log Đổi Món",          Url = "~/CanteenBread/ChangeLog",     Icon = "history"        },
                }
            },

            // Giám sát / Phó QL / Quản lý — 1 bản dùng chung (22/12/2026, trước chép 2 bản y hệt). Việc cần duyệt lên đầu,
            // có số đỏ (lấy chung số của Trang chủ, xem _Layout refreshAllBadges). "Duyệt đơn nghỉ phép" = trang duyệt thật
            // (LeaveApprovalList — Trang chủ / thông báo cũng mở trang này); TeamSchedule là trang SẮP LỊCH nghỉ.
            new SideMenuItem
            {
                Id = "Manager",
                Title = isSupervisor ? "Giám sát" : "Quản lý",
                Icon = isSupervisor ? "engineering" : "supervisor_account",
                VisibleWhen = () => isSupervisor || isManager || isDeputyManager,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Duyệt đơn nghỉ phép", Url = "~/Leave/LeaveApprovalList",       Icon = "event_available", BadgeId = "sideMgrLeaveBadge", Group = "approve" },
                    new SideMenuItem { Title = "Duyệt ra vào cổng",   Url = "~/GatePass/GpListForSupervisor",  Icon = "door_front",      BadgeId = "sideMgrGpBadge",    Group = "approve" },
                    new SideMenuItem { Title = "Danh sách Tăng ca",   Url = "~/OT/OtListForSupervisor",        Icon = "view_list",       BadgeId = "sideMgrOtBadge",    Group = "approve" },
                    new SideMenuItem { Title = "Xác nhận chấm công",  Url = "~/AttendanceConfirm/Index",       Icon = "schedule",        BadgeId = "sideMgrAttBadge",   Group = "approve" },
                    new SideMenuItem { Title = "Đánh giá nhân viên",  Url = "~/EvalReview/Index",              Icon = "fact_check",      BadgeId = "sideEvalBadge",     Group = "approve", VisibleWhen = () => EvalMenuOn },

                    new SideMenuItem { Title = "Sắp lịch nghỉ",       Url = "~/Leave/TeamSchedule",            Icon = "edit_calendar",   Group = "leave" },
                    new SideMenuItem { Title = "Lịch nghỉ & Cổng",    Url = "~/Leave/TeamCalendar",            Icon = "calendar_month",  Group = "leave" },

                    new SideMenuItem { Title = "DS nhân viên",        Url = "~/Employee/MyTeam",               Icon = "groups",          Group = "system" },
                    new SideMenuItem { Title = "Sơ đồ tổ chức",       Url = "~/OrgChart/Index",                Icon = "account_tree",    Group = "system" },
                }
            },

            new SideMenuItem
            {
                Id = "HR",
                Title = "Nhân sự",
                Icon = "groups",
                VisibleWhen = () => isHR || isAdmin,
                // Menu HR tách theo chức năng (05/12/2026: "nhiều quá HR không kiểm soát hết"): Nhân sự / Social / Quản trị / Hệ thống.
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Log Sắp Lịch Nghỉ",    Url = "~/Leave/LeaveAssignmentLog",   Icon = "assignment_late",        Group = "leave" },
                    new SideMenuItem { Title = "Danh sách Nghỉ phép",  Url = "~/Leave/LeaveListForHR",       Icon = "event_busy",             Group = "leave" },
                    new SideMenuItem { Title = "Sửa Absent Code ERP",  Url = "~/Leave/ErpAbsentManage",      Icon = "edit_note",              Group = "leave" },
                    new SideMenuItem { Title = "Thời hạn đăng ký nghỉ", Url = "~/Leave/TimeRules",           Icon = "schedule",               Group = "leave" },
                    new SideMenuItem { Title = "DS làm Chủ Nhật",       Url = "~/SundayLeave/Index",           Icon = "wb_sunny",               Group = "leave" },
                    new SideMenuItem { Title = "Sắp Lịch Toàn Công Ty", Url = "~/Leave/AdminAssignLeave",    Icon = "event_available",        Group = "leave", VisibleWhen = () => !isAdmin },
                    new SideMenuItem { Title = "Theo Dõi Yêu Cầu",      Url = "~/Leave/AdminManageRequests", Icon = "manage_history",         Group = "leave", VisibleWhen = () => !isAdmin },

                    new SideMenuItem { Title = "Danh sách Tăng ca",    Url = "~/OT/OtListForHR",             Icon = "view_list",              Group = "attendance" },
                    new SideMenuItem { Title = "Phiếu Ra Vào",          Url = "~/GatePass/GpListForHR",       Icon = "door_front",             Group = "attendance" },
                    new SideMenuItem { Title = "Xác nhận chấm công",   Url = "~/AttendanceConfirm/Hr",       Icon = "schedule",                Group = "attendance" },
                    new SideMenuItem { Title = "Quản lý Tăng ca",      Url = "~/OT/OtListForAdmin",          Icon = "edit_calendar",          Group = "attendance", VisibleWhen = () => !isAdmin },

                    new SideMenuItem { Title = "Hồ sơ đánh giá HĐ",     Url = "~/EmpEval/Cases",              Icon = "fact_check",              Group = "contract", VisibleWhen = () => EvalMenuOn },   // ẩn trên production tới khi xong (EmpEval:MenuEnabled)
                    new SideMenuItem { Title = "Phân công đánh giá HĐ", Url = "~/EvalAssign/Index",           Icon = "assignment_ind",          Group = "contract", VisibleWhen = () => EvalMenuOn },   // ẩn cả Phân công trên production (03/12/2026)
                    new SideMenuItem { Title = "Quy tắc đánh giá HĐ",   Url = "~/EmpEval/Rules",              Icon = "rule",                    Group = "contract", VisibleWhen = () => EvalMenuOn },   // ẩn trên production tới khi xong (EmpEval:MenuEnabled)
                    new SideMenuItem { Title = "Theo dõi nghỉ hưu",     Url = "~/Retirement/Index",           Icon = "elderly",                 Group = "contract" },   // 07/12/2026, mở 11/12/2026
                    new SideMenuItem { Title = "Nghỉ việc · In quyết định", Url = "~/Resign/Index",           Icon = "person_off",              Group = "contract" },   // 26/12/2026

                    new SideMenuItem { Title = "Chứng chỉ Đào tạo",    Url = "~/TrainingAdmin/Certificates",        Icon = "card_membership", Group = "training" },
                    new SideMenuItem { Title = "Quản lý Đào tạo",      Url = "~/TrainingAdmin/Index",             Icon = "school",             Group = "training" },
                    new SideMenuItem { Title = "Quy trình đào tạo",    Url = "~/TrainingAdmin/Guide",             Icon = "signpost",           Group = "training" },
                }
            },

            new SideMenuItem
            {
                Id = "HR_SOCIAL",
                Title = "Social",
                Icon = "campaign",
                VisibleWhen = () => isHR || isAdmin,
                // Social: hội thoại với NV, truyền thông nội bộ (bản tin, thông báo, survey, kaizen), quà
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Quản lý hội thoại",     Url = "~/HrInquiry/Index",             Icon = "forum",                 Group = "chat", BadgeId = "sideHrInqBadge" },
                    new SideMenuItem { Title = "Câu trả lời mẫu",       Url = "~/HrInquiry/CannedReplies",     Icon = "quickreply",            Group = "chat" },
                    new SideMenuItem { Title = "Báo cáo & Dashboard",     Url = "~/AdminInquiry/Report",        Icon = "bar_chart",              Group = "chat" },
                    new SideMenuItem { Title = "Đóng hội thoại hàng loạt", Url = "~/AdminInquiry/BulkClose",  Icon = "playlist_add_check",     Group = "chat", VisibleWhen = () => !isAdmin },

                    new SideMenuItem { Title = "Quản lý Bản tin",       Url = "~/BulletinAdmin/Manage",       Icon = "campaign",               Group = "media" },
                    new SideMenuItem { Title = "Bình luận bản tin",       Url = "~/BulletinAdmin/Comments",       Icon = "forum",                  Group = "media" },
                    new SideMenuItem { Title = "Thông báo",             Url = "~/AdminNoti/Index",            Icon = "campaign",               Group = "media" },
                    new SideMenuItem { Title = "Quản lý Survey",        Url = "~/SurveyAdmin/Index",           Icon = "poll",                   Group = "media" },
                    new SideMenuItem { Title = "Quản lý Kaizen",        Url = "~/KaizenAdmin/Index",           Icon = "tips_and_updates",       Group = "media", VisibleWhen = () => !isAdmin },

                    new SideMenuItem { Title = "Đợt quà",              Url = "~/GiftAdmin/BatchList",        Icon = "card_giftcard",          Group = "gift" },
                    new SideMenuItem { Title = "Danh mục Quà",         Url = "~/GiftAdmin/Catalog",          Icon = "redeem",                 Group = "gift" },
                    new SideMenuItem { Title = "Báo cáo Quà",          Url = "~/GiftAdmin/Report",           Icon = "bar_chart",              Group = "gift" },
                }
            },

            new SideMenuItem
            {
                Id = "HR_MANAGE",
                Title = "Quản trị",
                Icon = "manage_accounts",
                VisibleWhen = () => isHR || isAdmin,
                // Quản trị: tài khoản / nhân viên / phân quyền / phiếu lương / quy định, ăn uống
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Quản lý Tài khoản",   Url = "~/User/UserManager",            Icon = "manage_accounts",          Group = "account" },
                    new SideMenuItem { Title = "Toàn bộ nhân viên",   Url = "~/Employee/AllEmployees",       Icon = "groups",                   Group = "account" },
                    new SideMenuItem { Title = "Quản lý chữ ký",      Url = "~/SignatureAdmin/Index",        Icon = "draw",                     Group = "account" },
                    new SideMenuItem { Title = "Sơ đồ tổ chức",       Url = "~/OrgChart/Index",              Icon = "account_tree",             Group = "account" },
                    new SideMenuItem { Title = "Phân Quyền Phạm Vi",   Url = "~/UserDept/Index",              Icon = "shield",                  Group = "account" },
                    new SideMenuItem { Title = "Hồ sơ quản lý",        Url = "~/ManagerLink/Index",           Icon = "badge",                   Group = "account" },
                    new SideMenuItem { Title = "Quản lý Phiếu lương",  Url = "~/Payslip/Admin",              Icon = "account_balance_wallet",   Group = "account" },
                    new SideMenuItem { Title = "Quy định công ty",      Url = "~/Policy/Manage",              Icon = "policy",                 Group = "account" },

                    new SideMenuItem { Title = "Quản lý Thực đơn",     Url = "~/Menu/Manage",                Icon = "restaurant_menu",        Group = "canteen" },
                    new SideMenuItem { Title = "Quản lý Món ăn",       Url = "~/Menu/FoodManage",            Icon = "set_meal",               Group = "canteen" },
                    new SideMenuItem { Title = "Khoá đổi món",         Url = "~/MealLock/Index",                    Icon = "lock_clock",       Group = "canteen" },
                    new SideMenuItem { Title = "Phiếu Bánh",          Url = "~/CanteenBread/BreadQuota",           Icon = "bakery_dining",     Group = "canteen" },
                    new SideMenuItem { Title = "Log Đổi Món",         Url = "~/CanteenBread/ChangeLog",            Icon = "history",           Group = "canteen" },
                }
            },

            new SideMenuItem
            {
                Id = "HR_SYSTEM",
                Title = "Hệ thống",
                Icon = "admin_panel_settings",
                VisibleWhen = () => isHR || isAdmin,
                // Hệ thống: cấu hình app (trang chủ, link cài app, hướng dẫn, mẫu thông báo, hình work cd, thiết bị)
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Cấu hình Trang chủ",    Url = "~/HomeAdmin/Index",             Icon = "home_app_logo",           Group = "config" },
                    new SideMenuItem { Title = "Kho link cài app",      Url = "~/AppLinkAdmin/Index",          Icon = "phone_iphone",           Group = "config" },
                    new SideMenuItem { Title = "Quản lý Hướng dẫn",     Url = "~/Guide/Manage",                Icon = "menu_book",              Group = "config", VisibleWhen = () => !isAdmin },
                    new SideMenuItem { Title = "Quản lý Mẫu thông báo", Url = "~/NotiTemplate/Index",          Icon = "notifications",          Group = "config", VisibleWhen = () => !isAdmin },
                    new SideMenuItem { Title = "Hình minh hoạ Work Cd", Url = "~/WorkCdImage/Index",         Icon = "image",                   Group = "config" },
                    new SideMenuItem { Title = "Báo cáo thiết bị",      Url = "~/DeviceReport/Index",          Icon = "devices",                Group = "config", VisibleWhen = () => !isAdmin },
                }
            },

            new SideMenuItem
            {
                Id = "CSR",
                Title = "CSR",
                Icon = "support_agent",
                VisibleWhen = () => isCSR,
                // Menu CSR cũng khá dài — gom cụm theo màu giống menu HR (yêu cầu 2026-09-15),
                // dùng chung MenuGroupCatalog, mỗi cụm liền nhau + có nhãn màu riêng.
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Log Đổi Món",           Url = "~/CanteenBread/ChangeLog",     Icon = "history",         Group = "canteen" },

                    new SideMenuItem { Title = "Chứng chỉ Đào tạo",     Url = "~/TrainingAdmin/Certificates", Icon = "card_membership", Group = "training" },
                    new SideMenuItem { Title = "Quản lý Đào tạo",       Url = "~/TrainingAdmin/Index",        Icon = "school",          Group = "training" },
                    new SideMenuItem { Title = "Quy trình đào tạo",     Url = "~/TrainingAdmin/Guide",        Icon = "signpost",        Group = "training" },

                    new SideMenuItem { Title = "Phân loại nhanh",       Url = "~/HrInquiry/Triage",           Icon = "bolt",            Group = "chat" },
                    new SideMenuItem { Title = "Quản lý hội thoại",     Url = "~/HrInquiry/Index",            Icon = "forum",           Group = "chat", BadgeId = "sideHrInqBadge" },
                    // CSR toàn quyền như Admin (05/12/2026): danh sách quản trị có Mở khoá phụ trách / Xoá
                    new SideMenuItem { Title = "Quản trị hội thoại",    Url = "~/AdminInquiry/Index",         Icon = "admin_panel_settings", Group = "chat" },
                    new SideMenuItem { Title = "Chủ đề hội thoại",      Url = "~/AdminInquiry/Topics",        Icon = "topic",           Group = "chat" },
                    new SideMenuItem { Title = "Email nhắc hạn",        Url = "~/AdminInquiry/RemindEmails",  Icon = "forward_to_inbox", Group = "chat" },
                    new SideMenuItem { Title = "Câu trả lời mẫu",       Url = "~/HrInquiry/CannedReplies",    Icon = "quickreply",      Group = "chat" },
                    new SideMenuItem { Title = "Cài đặt trả lời",       Url = "~/HrInquiry/ReplySettings",    Icon = "admin_panel_settings",            Group = "chat" },
                    new SideMenuItem { Title = "Đóng hội thoại hàng loạt", Url = "~/HrInquiry/BulkClose",     Icon = "playlist_add_check", Group = "chat" },
                    new SideMenuItem { Title = "Báo cáo & Dashboard",     Url = "~/AdminInquiry/Report",        Icon = "bar_chart",       Group = "chat" },

                    new SideMenuItem { Title = "Quản lý Bản tin",       Url = "~/BulletinAdmin/Manage",       Icon = "campaign",        Group = "system" },
                    new SideMenuItem { Title = "Bình luận bản tin",       Url = "~/BulletinAdmin/Comments",       Icon = "forum",           Group = "system" },
                    new SideMenuItem { Title = "Quy định công ty",      Url = "~/Policy/Manage",              Icon = "policy",          Group = "system" },
                    new SideMenuItem { Title = "Quản lý Survey",        Url = "~/SurveyAdmin/Index",          Icon = "poll",            Group = "system" },
                    new SideMenuItem { Title = "Cấu hình Trang chủ",    Url = "~/HomeAdmin/Index",            Icon = "home_app_logo",   Group = "system" },
                    // CSR dùng chung trang gửi thông báo + toàn bộ NV với HR (2026-11-21)
                    new SideMenuItem { Title = "Thông báo",             Url = "~/AdminNoti/Index",            Icon = "campaign",        Group = "system" },
                    new SideMenuItem { Title = "Toàn bộ nhân viên",     Url = "~/Employee/AllEmployees",      Icon = "groups",          Group = "system" },
                    // Xem Kaizen (yêu cầu 2026-11-03) — CSR được thêm quyền vào thẳng KaizenAdminController.
                    new SideMenuItem { Title = "Xem Kaizen",            Url = "~/KaizenAdmin/Index",          Icon = "tips_and_updates", Group = "system" },
                }
            },

            // Lean (role phòng ban, 2026-10-27): Quản lý Bản tin + Quản lý khóa học + Chứng chỉ đào tạo (quyền như CSR ở 2 module này).
            new SideMenuItem
            {
                Id = "Lean",
                Title = "Lean",
                Icon = "lightbulb",
                VisibleWhen = () => isLean,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Quản lý Bản tin",  Url = "~/BulletinAdmin/Manage", Icon = "campaign" },
                    new SideMenuItem { Title = "Bình luận bản tin",  Url = "~/BulletinAdmin/Comments", Icon = "forum"       },
                    new SideMenuItem { Title = "Quản lý Đào tạo",  Url = "~/TrainingAdmin/Index",  Icon = "school"   },
                    new SideMenuItem { Title = "Quy trình đào tạo", Url = "~/TrainingAdmin/Guide",  Icon = "signpost" },
                    new SideMenuItem { Title = "Chứng chỉ Đào tạo", Url = "~/TrainingAdmin/Certificates", Icon = "card_membership" },
                    new SideMenuItem { Title = "Quản lý Kaizen",    Url = "~/KaizenAdmin/Index",     Icon = "tips_and_updates" },
                }
            },

            // GA (role phòng ban, 2026-11-06): chỉ thấy hội thoại CSR đã giao cho phòng GA (xem HrInquiryController.ScopePicRoles).
            new SideMenuItem
            {
                Id = "GA",
                Title = "GA",
                Icon = "business_center",
                VisibleWhen = () => isGA && !isMobileApp,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Hội thoại của phòng",  Url = "~/HrInquiry/Index",         Icon = "forum",      BadgeId = "sideHrInqBadge" },
                    new SideMenuItem { Title = "Câu trả lời mẫu",      Url = "~/HrInquiry/CannedReplies", Icon = "quickreply" },
                }
            },

            // Công đoàn (role phòng ban, 2026-12-01): giống GA — chỉ trả lời hội thoại CSR giao cho Công đoàn,
            // gửi / duyệt theo Cài đặt trả lời (mặc định soạn nháp, CSR duyệt).
            new SideMenuItem
            {
                Id = "CongDoan",
                Title = "Công đoàn",
                Icon = "groups",
                VisibleWhen = () => isCongDoan && !isMobileApp,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Hội thoại của phòng",  Url = "~/HrInquiry/Index",         Icon = "forum",      BadgeId = "sideHrInqBadge" },
                    new SideMenuItem { Title = "Câu trả lời mẫu",      Url = "~/HrInquiry/CannedReplies", Icon = "quickreply" },
                }
            },

            new SideMenuItem
            {
                Id = "Teacher",
                Title = "Giảng dạy",
                Icon = "school",
                VisibleWhen = () => isActiveTeacher && !isMobileApp && !isExpat && !isCanteen,
                Children = new List<SideMenuItem>
                {
                    new SideMenuItem { Title = "Lớp giảng dạy",       Url = "~/TrainingTeach/MyClasses",      Icon = "dashboard"   },
                }
            },

            new()
            {
                Id = "Canteen",
                Title = "Nhà bếp",
                Icon = "restaurant_menu",
                VisibleWhen = () => isCanteen,
                Children = [
                    new() { Title = "Thực đơn hôm nay",  Url = "~/Menu/Today",      Icon = "today"         },
                    new() { Title = "Thực đơn tuần",     Url = "~/Menu/ThisWeek",   Icon = "date_range"    },
                    new() { Title = "Quản lý Thực đơn",  Url = "~/Menu/Manage",     Icon = "edit_calendar" },
                    new() { Title = "Quản lý Món ăn",    Url = "~/Menu/FoodManage", Icon = "set_meal"      },
                    new() { Title = "Khoá đổi món",      Url = "~/MealLock/Index",            Icon = "lock_clock"    },
                    new() { Title = "Phiếu Bánh",       Url = "~/CanteenBread/BreadQuota",  Icon = "bakery_dining" },
                    new() { Title = "Log Đổi Món",      Url = "~/CanteenBread/ChangeLog",   Icon = "history"       },
                    // Căn tin trả lời phản ánh về món ăn (2026-11-25) — bản nháp chờ CSR duyệt (Cài đặt trả lời)
                    new() { Title = "Phản ánh món ăn",  Url = "~/HrInquiry/Index",          Icon = "forum", BadgeId = "sideHrInqBadge" },
                ]
            },

            new()
            {
                Id = "Admin",
                Title = "Admin",   // đổi từ "Quản trị" (05/12/2026) — trùng tên menu "Quản trị" mới của HR (Admin cũng thấy menu HR)
                Icon = "admin_panel_settings",
                VisibleWhen = () => isAdmin,
                // Menu Admin cũng khá dài — gom cụm theo màu như menu HR (yêu cầu 2026-09-10).
                Children = [
                    new() { Title = "Sắp Lịch Toàn Công Ty", Url = "~/Leave/AdminAssignLeave",    Icon = "event_available", Group = "leave" },
                    new() { Title = "Theo Dõi Yêu Cầu",      Url = "~/Leave/AdminManageRequests", Icon = "manage_history",  Group = "leave" },

                    new() { Title = "Quản lý Tăng ca",       Url = "~/OT/OtListForAdmin",         Icon = "edit_calendar",   Group = "attendance" },

                    new() { Title = "Danh sách cấp Bánh cố định", Url = "~/CanteenBread/BreadQuota", Icon = "bakery_dining", Group = "canteen" },

                    new() { Title = "Quản lý hội thoại",     Url = "~/AdminInquiry/Index",        Icon = "forum",           Group = "chat" },
                    new() { Title = "Chủ đề hội thoại",      Url = "~/AdminInquiry/Topics",       Icon = "topic",           Group = "chat" },
                    new() { Title = "Email nhắc hạn",        Url = "~/AdminInquiry/RemindEmails", Icon = "forward_to_inbox", Group = "chat" },
                    new() { Title = "Câu trả lời mẫu",       Url = "~/AdminInquiry/CannedReplies", Icon = "quickreply",     Group = "chat" },
                    // "Đóng hội thoại hàng loạt" bỏ khỏi menu Admin: Admin chỉ xem hội thoại (05/12/2026) — CSR dùng HrInquiry/BulkClose
                    new() { Title = "Báo cáo & Dashboard",    Url = "~/AdminInquiry/Report",       Icon = "bar_chart",       Group = "chat" },

                    new() { Title = "Quản lý Hướng dẫn",     Url = "~/Guide/Manage",              Icon = "menu_book",       Group = "system" },
                    new() { Title = "Kho link cài app",      Url = "~/AppLinkAdmin/Index",        Icon = "phone_iphone",    Group = "system" },
                    new() { Title = "Báo cáo thiết bị",      Url = "~/DeviceReport/Index",        Icon = "devices",         Group = "system" },
                    new() { Title = "Quản lý Mẫu thông báo",  Url = "~/NotiTemplate/Index",        Icon = "notifications",   Group = "system" },
                    //new() { Title = "Gửi thông báo",          Url = "~/AdminNoti/Create",          Icon = "edit_notifications" },
                    new() { Title = "Thông báo",       Url = "~/AdminNoti/Index",           Icon = "campaign",        Group = "system" },
                    new() { Title = "Quản lý Kaizen",  Url = "~/KaizenAdmin/Index",         Icon = "tips_and_updates", Group = "system" },
                    new() { Title = "Tra cứu Danh bạ NV",    Url = "~/Directory/Index",           Icon = "contact_page",    Group = "system" },
                ]
            },
        };

        // Thứ tự theo vai trò (22/12/2026): Trang chủ → nhóm công việc của vai trò (Quản lý / HR / CSR / Thư ký…) →
        // Cá nhân → Bảo trì → Tiện ích. Công nhân không có nhóm vai trò nên vẫn là Trang chủ → Cá nhân → …
        string[] tail = { "Worker", "Maintenance", "Utility" };
        return all.Where(m => m.Id == "HomeLink")
                  .Concat(all.Where(m => m.Id != "HomeLink" && !tail.Contains(m.Id)))
                  .Concat(tail.Select(id => all.FirstOrDefault(m => m.Id == id)).Where(m => m != null)!)
                  .ToList()!;
    }
}
