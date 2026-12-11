-- NV xác nhận tiếp tục tái ký HĐ (yêu cầu HR 10/12/2026) — CHƯA CHẠY, user duyệt rồi mới chạy.
-- Code (EmpEvalWorkerConfirmService) tự kiểm ALL_TAB_COLUMNS: chưa chạy script này thì job / API / trang HR bỏ qua êm.
-- Sau khi chạy vẫn TẮT cho tới khi bật appsettings HR_api: "EmpEval": { "WorkerConfirmEnabled": true } (HR duyệt câu chữ 4 mẫu trước).
-- Lịch sử mọi lần chọn / gửi / nhắc ghi vào HR_EVAL_CASE_LOG
-- (ACTION WK_SEND | WK_RESEND | WK_REMIND | WK_AGREE | WK_DISAGREE | WK_NORESP) — không tạo bảng log mới.
--
-- TRƯỚC KHI CHẠY: kiểm độ dài cột thông báo (body VI ~420 ký tự sau khi điền):
--   SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, DATA_LENGTH, CHAR_LENGTH FROM ALL_TAB_COLUMNS
--    WHERE OWNER = 'HRMS' AND TABLE_NAME IN ('HR_NOTIFICATIONS','HR_NOTI_TEMPLATES')
--      AND COLUMN_NAME IN ('TITLE','BODY','TITLE_EN','BODY_EN','TITLE_VI','BODY_VI');

ALTER TABLE HRMS.HR_EVAL_CASE ADD (
    WK_STATUS     VARCHAR2(10),     -- NULL chưa gửi | PENDING | AGREE | DISAGREE | NORESP
    WK_ROUND      NUMBER(3),        -- lượt gửi: 1 = tự động, >=2 = HR gửi lại
    WK_SENT_DT    DATE,             -- lần gửi gần nhất
    WK_DUE        DATE,             -- hạn chót (23:59:59 của ngày hạn)
    WK_REMIND_DT  DATE,             -- đã nhắc trong lượt hiện tại (reset khi gửi lại)
    WK_ANSWER_DT  DATE              -- lần NV chọn gần nhất
);
ALTER TABLE HRMS.HR_EVAL_CASE ADD CONSTRAINT CHK_EVCS_WK_STATUS
    CHECK (WK_STATUS IS NULL OR WK_STATUS IN ('PENDING','AGREE','DISAGREE','NORESP'));
CREATE INDEX HRMS.IDX_EVCS_WK ON HRMS.HR_EVAL_CASE (WK_STATUS, WK_DUE) TABLESPACE HRMSD;

-- Placeholder: {endDate} {jobName} {dueDate} {nextContract} {nextContractEn} {nextFrom}
INSERT INTO HRMS.HR_NOTI_TEMPLATES (TEMPLATE_KEY, TITLE_VI, BODY_VI, TITLE_EN, BODY_EN, IS_ACTIVE) VALUES
('EVAL_WK_ASK', N'Xác nhận tái ký hợp đồng lao động',
 N'Hợp đồng hiện tại có hiệu lực đến hết ngày {endDate}. Công việc hiện tại của bạn là: {jobName}. Bạn cần xác nhận đồng ý hoặc không đồng ý gia hạn hợp đồng với công ty trước hết ngày {dueDate}. Nếu đồng ý, hợp đồng tiếp theo của bạn là HĐLĐ {nextContract}. Bấm vào đây để xác nhận.',
 'Please confirm your contract renewal',
 'Your current contract is valid until {endDate}. Your current job: {jobName}. Please confirm whether you agree to renew your contract with the company by the end of {dueDate}. If you agree, your next contract will be a {nextContractEn}. Tap here to confirm.', 1);

INSERT INTO HRMS.HR_NOTI_TEMPLATES (TEMPLATE_KEY, TITLE_VI, BODY_VI, TITLE_EN, BODY_EN, IS_ACTIVE) VALUES
('EVAL_WK_REMIND', N'Nhắc: xác nhận tái ký hợp đồng',
 N'Bạn chưa xác nhận tái ký hợp đồng lao động (hết hạn ngày {endDate}). Hạn xác nhận: hết ngày {dueDate}. Bấm vào đây để xác nhận.',
 'Reminder: confirm your contract renewal',
 'You have not confirmed your contract renewal yet (current contract ends {endDate}). Deadline: end of {dueDate}. Tap here to confirm.', 1);

INSERT INTO HRMS.HR_NOTI_TEMPLATES (TEMPLATE_KEY, TITLE_VI, BODY_VI, TITLE_EN, BODY_EN, IS_ACTIVE) VALUES
('EVAL_WK_AGREED', N'Bạn đã đồng ý tái ký hợp đồng',
 N'Bạn đã đồng ý ký tiếp hợp đồng lao động cùng công ty, Hợp đồng tiếp theo của bạn là HĐLĐ {nextContract}. Hợp đồng bản giấy nếu công ty đồng ý tái ký HĐ với bạn sẽ được bổ sung trong vòng 30 ngày kể từ ngày HĐLĐ hiện tại hết hạn.',
 'You agreed to renew your contract',
 'You have agreed to continue your labor contract with the company. Your next contract will be a {nextContractEn}. If the company agrees to renew, the paper contract will be provided within 30 days from the end date of your current contract.', 1);

INSERT INTO HRMS.HR_NOTI_TEMPLATES (TEMPLATE_KEY, TITLE_VI, BODY_VI, TITLE_EN, BODY_EN, IS_ACTIVE) VALUES
('EVAL_WK_DISAGREED', N'Bạn không đồng ý tái ký hợp đồng',
 N'Vui lòng liên hệ PNS để nộp đơn Thông báo chấm dứt hợp đồng lao động trước hết ngày {dueDate}, nếu không nộp thông báo chấm dứt HĐLĐ thì hợp đồng mới được tự động gia hạn kể từ ngày {nextFrom}.',
 'You did not agree to renew your contract',
 'Please contact the HR department to submit a Notice of Labor Contract Termination by the end of {dueDate}. If no termination notice is submitted, the new contract will be renewed automatically from {nextFrom}.', 1);
COMMIT;

-- ROLLBACK:
-- DELETE FROM HRMS.HR_NOTI_TEMPLATES WHERE TEMPLATE_KEY IN ('EVAL_WK_ASK','EVAL_WK_REMIND','EVAL_WK_AGREED','EVAL_WK_DISAGREED');
-- DROP INDEX HRMS.IDX_EVCS_WK; ALTER TABLE HRMS.HR_EVAL_CASE DROP CONSTRAINT CHK_EVCS_WK_STATUS;
-- ALTER TABLE HRMS.HR_EVAL_CASE DROP (WK_STATUS, WK_ROUND, WK_SENT_DT, WK_DUE, WK_REMIND_DT, WK_ANSWER_DT);
