/**
 * TimePickerHelper — dropdown chọn giờ/phút có icon + buổi trong ngày (Đêm/Sáng/Trưa/Chiều/Tối),
 * thay cho input[type=time] trần. Tách ra dùng chung sau khi thấy lặp lại giữa Gate Pass và
 * Attendance Confirm/WorkerForm (yêu cầu 2026-09-22).
 *
 * Markup cần có sẵn cho mỗi "prefix" (VD prefix = "wfTimeIn"):
 *   <select id="wfTimeInHour"></select>
 *   <select id="wfTimeInMin"></select>
 *   <input type="hidden" id="wfTimeIn" />   -- lưu giá trị "HH:mm", đọc/ghi qua $('#wfTimeIn').val()
 *
 * Usage:
 *   TimePickerHelper.init('wfTimeIn');                       // build options + wire change events
 *   TimePickerHelper.setValue('wfTimeIn', '07:30', isAuto);  // set giá trị (isAuto = true để tô màu gợi ý tự động)
 *   TimePickerHelper.getValue('wfTimeIn');                   // đọc lại "HH:mm" hiện tại
 *   TimePickerHelper.setRange('wfTimeIn', { min: '07:30', max: null });  // giới hạn theo ca làm việc
 *   TimePickerHelper.init('ctOut', null, { allowEmpty: true });  // ô được bỏ trống: thêm "--", getValue() = '' khi chưa chọn
 *     (giờ công tác ở Đơn nghỉ phép / Sắp lịch — gộp vào helper 25/12/2026)
 *
 * CSS đi kèm: ~/css/time-picker.css (class .time-picker, .hour-select, .min-select, .auto-time).
 */
(function (window, document) {
    'use strict';

    var _ranges = {}; // prefix -> {min, max} đang áp dụng — cần nhớ lại để lọc phút mỗi khi đổi giờ
    var _empty = {};  // prefix -> true: ô được bỏ trống (có lựa chọn "--")
    function addEmpty(sel, prefix) {
        if (!_empty[prefix]) return;
        var o = document.createElement('option'); o.value = ''; o.text = '--';
        sel.insertBefore(o, sel.firstChild);
    }

    // Nhãn buổi trong ngày theo ngôn ngữ giao diện. NV nước ngoài (Expat) thấy Anh/Hàn —
    // window.UI_LANG do _LayoutExpat đặt trước mọi script; layout tiếng Việt không đặt nên mặc định 'vi'.
    var _BAND_LABELS = {
        vi: ['Đêm', 'Sáng', 'Trưa', 'Chiều', 'Tối'],
        en: ['Night', 'Morning', 'Noon', 'Afternoon', 'Evening'],
        ko: ['새벽', '오전', '정오', '오후', '저녁']
    };
    function bandLabel(i) {
        var set = _BAND_LABELS[window.UI_LANG] || _BAND_LABELS.vi;
        return set[i];
    }

    function hourBand(h) {
        if (h <= 4)  return { icon: '🌙', label: bandLabel(0), color: '#4c1d95' };
        if (h <= 10) return { icon: '🌅', label: bandLabel(1), color: '#c2410c' };
        if (h <= 12) return { icon: '☀️', label: bandLabel(2), color: '#b45309' };
        if (h <= 17) return { icon: '🌤️', label: bandLabel(3), color: '#0369a1' };
        return             { icon: '🌆', label: bandLabel(4), color: '#1e293b' };
    }

    function makeHourOption(h) {
        var band = hourBand(h);
        var hh = String(h).padStart(2, '0');
        var o = document.createElement('option');
        o.value = hh;
        o.text  = band.icon + ' ' + hh + 'h ' + band.label;
        o.style.color = band.color;
        return o;
    }

    function el(prefix, suffix) { return document.getElementById(prefix + suffix); }

    var toMin = function (v) { var p = v.split(':'); return parseInt(p[0], 10) * 60 + parseInt(p[1], 10); };
    // Khoảng VẮT QUA NỬA ĐÊM: min > max (VD ca D1 14:00-22:00 + tăng ca 3h → ra từ 13:45 tới 01:00 hôm sau).
    function isWrap(min, max) { return !!(min && max && toMin(min) > toMin(max)); }

    // min/max: "HH:mm" hoặc null/undefined = không giới hạn phía đó
    function withinRange(h, m, min, max) {
        // Khoảng qua nửa đêm: hợp lệ khi ≥ min (tối hôm đó) HOẶC ≤ max (rạng sáng hôm sau) — trước
        // 24/12/2026 chỉ hiểu khoảng thường nên chỉ còn 00h–01h, NV về sớm 18h30 không chọn được.
        if (isWrap(min, max)) { var t = h * 60 + m; return t >= toMin(min) || t <= toMin(max); }
        if (min) {
            var minP = min.split(':'); var minH = parseInt(minP[0], 10), minM = parseInt(minP[1], 10);
            if (h < minH || (h === minH && m < minM)) return false;
        }
        if (max) {
            var maxP = max.split(':'); var maxH = parseInt(maxP[0], 10), maxM = parseInt(maxP[1], 10);
            if (h > maxH || (h === maxH && m > maxM)) return false;
        }
        return true;
    }

    function buildHourOptions(hourSel, range) {
        var min = range && range.min, max = range && range.max;
        hourSel.innerHTML = '';
        // Khoảng qua nửa đêm: liệt kê từ giờ sàn tới 23h rồi 00h… (theo thứ tự thời gian thật)
        var startH = isWrap(min, max) ? parseInt(min.split(':')[0], 10) : 0;
        for (var i = 0; i < 24; i++) {
            var h = (startH + i) % 24;
            // Giờ h hợp lệ nếu có ít nhất 1 mốc phút (bước 5) nằm trong khoảng — tránh liệt kê giờ
            // rỗng (VD ca bắt đầu 07:30 thì 07h vẫn hợp lệ vì còn phút 30-55, nhưng 06h thì không).
            var hasValidMinute = false;
            for (var m = 0; m < 60; m += 5) { if (withinRange(h, m, min, max)) { hasValidMinute = true; break; } }
            if (hasValidMinute) hourSel.appendChild(makeHourOption(h));
        }

        // Lưới an toàn: khoảng min/max mâu thuẫn (VD min 14:00 > max 01:01 do tăng ca qua nửa đêm)
        // sẽ không sinh được giờ nào -> ô rỗng, điện thoại hiện "No Options" và người dùng KẸT
        // hẳn, không khai được. Thà bỏ giới hạn còn hơn để người dùng không làm gì được; phía
        // server vẫn kiểm tra lại giờ gửi lên.
        if (!hourSel.options.length) {
            for (var h2 = 0; h2 < 24; h2++) hourSel.appendChild(makeHourOption(h2));
        }
    }

    function buildMinuteOptions(minSel, hour, range) {
        var min = range && range.min, max = range && range.max;
        minSel.innerHTML = '';
        for (var m = 0; m < 60; m += 5) {
            if (!withinRange(hour, m, min, max)) continue;
            var o = document.createElement('option');
            var mm = String(m).padStart(2, '0');
            o.value = mm; o.text = mm;
            minSel.appendChild(o);
        }
        // Cùng lý do với buildHourOptions — không để ô Phút rỗng.
        if (!minSel.options.length) {
            for (var m2 = 0; m2 < 60; m2 += 5) {
                var o2 = document.createElement('option');
                var mm2 = String(m2).padStart(2, '0');
                o2.value = mm2; o2.text = mm2;
                minSel.appendChild(o2);
            }
        }
    }

    function sync(prefix, onChange) {
        var hourSel = el(prefix, 'Hour'), minSel = el(prefix, 'Min'), hidden = el(prefix, '');
        if (!hourSel || !minSel) return;
        if (_empty[prefix] && (!hourSel.value || !minSel.value)) { if (hidden) hidden.value = ''; }
        else if (hidden) hidden.value = hourSel.value + ':' + minSel.value;
        hourSel.classList.remove('auto-time');
        minSel.classList.remove('auto-time');
        if (typeof onChange === 'function') onChange();
    }

    /**
     * @param {string} prefix
     * @param {function} [onChange] gọi mỗi khi người dùng đổi giờ/phút (sau khi đã đồng bộ input ẩn)
     */
    function init(prefix, onChange, opts) {
        var hourSel = el(prefix, 'Hour'), minSel = el(prefix, 'Min');
        if (!hourSel || !minSel) return;
        _empty[prefix] = !!(opts && opts.allowEmpty);

        buildHourOptions(hourSel, null);
        buildMinuteOptions(minSel, parseInt(hourSel.value, 10) || 0, null);
        addEmpty(hourSel, prefix); addEmpty(minSel, prefix);
        if (_empty[prefix]) { hourSel.value = ''; minSel.value = ''; }

        hourSel.onchange = function () {
            // Ô được trống: chọn "--" ở Giờ thì Phút cũng về "--"
            if (_empty[prefix] && !hourSel.value) { minSel.value = ''; sync(prefix, onChange); return; }
            // Đổi giờ → phút hợp lệ có thể đổi theo (VD ca giới hạn tới 16h30, chọn 16h thì phút
            // chỉ còn 00-30) — rebuild lại theo range đang áp dụng cho prefix này, giữ nguyên nếu có thể.
            var range = _ranges[prefix];
            var curM = minSel.value;
            buildMinuteOptions(minSel, parseInt(hourSel.value, 10), range);
            addEmpty(minSel, prefix);
            var stillValid = curM !== '' && Array.prototype.some.call(minSel.options, function (o) { return o.value === curM; });
            // vừa chọn giờ mà phút đang "--" -> lấy mốc phút hợp lệ đầu tiên cho tiện
            var firstReal = Array.prototype.find.call(minSel.options, function (o) { return o.value !== ''; });
            minSel.value = stillValid ? curM : (firstReal ? firstReal.value : '00');
            sync(prefix, onChange);
        };
        minSel.onchange = function () { sync(prefix, onChange); };
    }

    /**
     * Giới hạn giờ/phút chọn được theo ca làm việc (VD Gate Pass/WorkerForm chặn không cho chọn
     * ngoài giờ ca). Gọi TRƯỚC setValue() để options đã đúng phạm vi lúc set giá trị.
     * @param {string} prefix
     * @param {{min?: string, max?: string}|null} range  "HH:mm" — null/{} = bỏ giới hạn (24h đầy đủ)
     */
    function setRange(prefix, range) {
        var hourSel = el(prefix, 'Hour'), minSel = el(prefix, 'Min');
        if (!hourSel || !minSel) return;
        _ranges[prefix] = range || null;

        var curH = hourSel.value, curM = minSel.value;
        buildHourOptions(hourSel, range);
        addEmpty(hourSel, prefix);
        var hourStillValid = Array.prototype.some.call(hourSel.options, function (o) { return o.value === curH; });
        hourSel.value = hourStillValid ? curH : (hourSel.options[0] ? hourSel.options[0].value : '00');

        buildMinuteOptions(minSel, parseInt(hourSel.value, 10) || 0, range);
        addEmpty(minSel, prefix);
        var minStillValid = Array.prototype.some.call(minSel.options, function (o) { return o.value === curM; });
        minSel.value = minStillValid ? curM : (minSel.options[0] ? minSel.options[0].value : '00');
    }

    /**
     * @param {string} prefix
     * @param {string} hhmm  "HH:mm", hoặc rỗng để reset về 00:00
     * @param {boolean} [isAuto] tô màu xanh nhạt (gợi ý tự động, chưa phải NV/HR tự chọn)
     * @param {boolean} [exact] true = giữ nguyên hhmm gốc khi gửi lên (KHÔNG làm tròn 5 phút) — dùng
     *   cho phía đã có giờ ERP thật/bị khóa không cho sửa, tránh lệch tới ~2.5 phút so với giờ quẹt
     *   thẻ thật khi submit (review 2026-09-22). Dropdown vẫn chỉ hiển thị gần đúng theo bước 5 phút
     *   vì phía đó luôn bị disable/ẩn, không ai thao tác — chỉ input ẩn gửi đi là cần chính xác.
     */
    function setValue(prefix, hhmm, isAuto, exact) {
        var hourSel = el(prefix, 'Hour'), minSel = el(prefix, 'Min'), hidden = el(prefix, '');
        if (!hourSel || !minSel) return;

        if (!hhmm) {
            var z = _empty[prefix] ? '' : '00';
            hourSel.value = z; minSel.value = z;
            if (hidden) hidden.value = '';
            hourSel.classList.remove('auto-time'); minSel.classList.remove('auto-time');
            return;
        }

        var parts = hhmm.split(':');
        var h = parseInt(parts[0], 10), m = parseInt(parts[1], 10);
        if (!Number.isFinite(h) || !Number.isFinite(m)) {
            hourSel.value = '00'; minSel.value = '00';
            if (hidden) hidden.value = '';
            hourSel.classList.remove('auto-time'); minSel.classList.remove('auto-time');
            return;
        }
        var mm = Math.round(m / 5) * 5;
        if (mm === 60) { mm = 0; h = (h + 1) % 24; }
        var hStr = String(h).padStart(2, '0'), mStr = String(mm).padStart(2, '0');

        hourSel.value = hStr;
        // BUG THẬT (2026-10-22): phải build lại options của ô Phút theo ĐÚNG giờ hStr trước khi gán
        // giá trị — nếu không, minSel vẫn đang giữ options của giờ CŨ (VD giờ trung gian lúc
        // setRange() chạy trước đó), gán minSel.value = mStr vào option KHÔNG TỒN TẠI sẽ bị trình
        // duyệt âm thầm bỏ qua (giữ nguyên giá trị cũ) — case thật: ca N6 tăng ca sau 3h, chọn
        // 19:10 nhưng ô Phút bị kẹt ở "55" (option duy nhất còn lại từ lúc setRange tính trần/sàn).
        buildMinuteOptions(minSel, h, _ranges[prefix]);
        addEmpty(minSel, prefix);
        minSel.value = mStr;
        if (hidden) hidden.value = exact ? hhmm : (hStr + ':' + mStr);
        hourSel.classList.toggle('auto-time', !!isAuto);
        minSel.classList.toggle('auto-time', !!isAuto);
    }

    function getValue(prefix) {
        var hidden = el(prefix, '');
        return hidden ? hidden.value : '';
    }

    window.TimePickerHelper = { init: init, setValue: setValue, getValue: getValue, setRange: setRange };

    // Giờ trên phiếu ra cổng. Phiếu lưu theo NGÀY CA: ca đêm 19/12 ra 05:00 lưu là "19/12 05:00" nhưng thật là 05:00
    // sáng 20/12. Giờ rơi vào sáng hôm sau (trước giờ vào ca đêm NIGHT_STIME, hoặc đã lưu sang ngày sau) hiện kèm ngày thật
    // "05:00 (20/12)" — chỉ số, không chữ nên dùng được cả màn Expat. Trước đây chỉ hiện "05:00" cạnh ngày 19/12 làm
    // quản lý tưởng NV đăng ký sai rồi từ chối (vụ 23031708, 21/12/2026). item = 1 dòng phiếu (OUT_TIME/IN_TIME/NIGHT_STIME).
    // Ngày giờ THẬT của 1 mốc giờ trên phiếu (Date), null nếu trống
    function gpRealTime(v, item) {
        var d = v ? new Date(v) : null;
        if (!d || isNaN(d)) return null;
        var w = new Date((item && (item.OUT_TIME || item.IN_TIME)) || v);
        var sameDay = d.getFullYear() === w.getFullYear() && d.getMonth() === w.getMonth() && d.getDate() === w.getDate();
        var ns = item && item.NIGHT_STIME ? String(item.NIGHT_STIME).replace(':', '') : '';
        var hm = ('0' + d.getHours()).slice(-2) + ('0' + d.getMinutes()).slice(-2);
        if (sameDay && ns.length === 4 && hm < ns) d.setDate(d.getDate() + 1);
        return d;
    }

    // "HH:mm", thêm "(dd/mm)" khi giờ thật rơi sang ngày sau ngày ca
    function gpClock(v, item) {
        var d = gpRealTime(v, item);
        if (!d) return '-';
        var hhmm = ('0' + d.getHours()).slice(-2) + ':' + ('0' + d.getMinutes()).slice(-2);
        var w = new Date((item && (item.OUT_TIME || item.IN_TIME)) || v);
        if (d.getFullYear() === w.getFullYear() && d.getMonth() === w.getMonth() && d.getDate() === w.getDate()) return hhmm;
        var dm = ('0' + d.getDate()).slice(-2) + '/' + ('0' + (d.getMonth() + 1)).slice(-2);
        return hhmm + ' <small class="text-warning fw-bold" title="' + dm + '/' + d.getFullYear() + '">(' + dm + ')</small>';
    }
    window.gpRealTime = gpRealTime;
    window.gpClock = gpClock;

}(window, document));
