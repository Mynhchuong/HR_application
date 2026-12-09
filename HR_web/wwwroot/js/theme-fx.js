/**
 * Hiệu ứng theo mùa — hạt rơi trên MỌI trang (09/12/2026, user: "lấp lánh rơi rơi, mọi page không riêng Home").
 * Nạp ở Shared/_ThemeHead.cshtml (cả 2 layout + 2 trang Đăng nhập) khi theme đang bật hiệu ứng.
 * Chạy LIÊN TỤC nhưng nhẹ: ít hạt, tối đa 30 khung/giây, dừng khi trang ẩn (app chạy nền) và chạy lại khi hiện.
 * Không chạy khi: NV tắt "Hiệu ứng theo mùa" trong Cài đặt (localStorage mysamho.themeFx = 'off'),
 * hoặc máy bật "giảm chuyển động". Canvas nằm dưới header / thanh dưới / hộp thoại, không chặn bấm.
 * Tự vẽ hình (hạt lấp lánh, tuyết, hoa mai/đào, cờ giấy, sao, đèn lồng, pháo hoa) — không dùng ảnh ngoài.
 */
(function () {
    'use strict';
    var theme = document.documentElement.getAttribute('data-theme');
    if (!theme) return;
    try { if (localStorage.getItem('mysamho.themeFx') === 'off') return; } catch (e) { }
    if (window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

    var FRAME_MS = 1000 / 30;          // 30 khung/giây là đủ mượt cho hạt rơi chậm, đỡ nửa công so với 60
    var cv = document.createElement('canvas');
    cv.className = 'theme-fx-canvas';
    var ctx = cv.getContext('2d');
    if (!ctx) return;
    var dpr = Math.min(window.devicePixelRatio || 1, 2), W = 0, H = 0;
    function size() { W = window.innerWidth; H = window.innerHeight; cv.width = W * dpr; cv.height = H * dpr; ctx.setTransform(dpr, 0, 0, dpr, 0, 0); }

    var rnd = function (a, b) { return a + Math.random() * (b - a); };
    var pick = function (arr) { return arr[Math.floor(Math.random() * arr.length)]; };

    // ── Hình ──
    function flower(x, y, r, petal, core, rot) {          // hoa 5 cánh (mai / đào)
        ctx.save(); ctx.translate(x, y); ctx.rotate(rot); ctx.fillStyle = petal;
        for (var i = 0; i < 5; i++) { ctx.beginPath(); ctx.ellipse(0, -r * .62, r * .42, r * .58, 0, 0, Math.PI * 2); ctx.fill(); ctx.rotate(Math.PI * 2 / 5); }
        ctx.fillStyle = core; ctx.beginPath(); ctx.arc(0, 0, r * .28, 0, Math.PI * 2); ctx.fill(); ctx.restore();
    }
    function star(x, y, r, color, rot) {
        ctx.save(); ctx.translate(x, y); ctx.rotate(rot); ctx.fillStyle = color; ctx.beginPath();
        for (var i = 0; i < 10; i++) { var rr = i % 2 ? r * .45 : r, a = i * Math.PI / 5 - Math.PI / 2; ctx.lineTo(Math.cos(a) * rr, Math.sin(a) * rr); }
        ctx.closePath(); ctx.fill(); ctx.restore();
    }
    function heart(x, y, r, color, rot) {
        ctx.save(); ctx.translate(x, y); ctx.rotate(rot); ctx.fillStyle = color; ctx.beginPath();
        ctx.moveTo(0, r * .35); ctx.bezierCurveTo(-r * 1.1, -r * .45, -r * .45, -r * 1.1, 0, -r * .45);
        ctx.bezierCurveTo(r * .45, -r * 1.1, r * 1.1, -r * .45, 0, r * .35); ctx.fill(); ctx.restore();
    }
    function snow(x, y, r, color) {
        ctx.save(); ctx.translate(x, y); ctx.strokeStyle = color; ctx.lineWidth = Math.max(1, r * .22); ctx.lineCap = 'round';
        for (var i = 0; i < 3; i++) { ctx.beginPath(); ctx.moveTo(-r, 0); ctx.lineTo(r, 0); ctx.stroke(); ctx.rotate(Math.PI / 3); }
        ctx.restore();
    }
    function lantern(x, y, r, color) {
        ctx.save(); ctx.translate(x, y);
        ctx.shadowColor = color; ctx.shadowBlur = r * 1.4;
        ctx.fillStyle = color; ctx.beginPath(); ctx.ellipse(0, 0, r, r * .85, 0, 0, Math.PI * 2); ctx.fill();
        ctx.shadowBlur = 0; ctx.fillStyle = '#facc15'; ctx.fillRect(-r * .45, -r * 1.0, r * .9, r * .25); ctx.fillRect(-r * .45, r * .78, r * .9, r * .25);
        ctx.restore();
    }
    // Hạt lấp lánh (Mùa đông): chấm sáng có quầng, độ sáng nhấp nháy; vài hạt loé chữ thập
    function sparkle(p, t) {
        var a = .45 + .55 * Math.abs(Math.sin(t * p.tw + p.ph));
        ctx.save(); ctx.translate(p.x, p.y); ctx.globalAlpha = a;
        var g = ctx.createRadialGradient(0, 0, 0, 0, 0, p.r * 2.6);
        g.addColorStop(0, p.c); g.addColorStop(.35, p.c); g.addColorStop(1, 'rgba(255,255,255,0)');
        ctx.fillStyle = g; ctx.beginPath(); ctx.arc(0, 0, p.r * 2.6, 0, Math.PI * 2); ctx.fill();
        if (p.k && a > .8) {                                  // loé chữ thập lúc sáng nhất
            ctx.strokeStyle = p.c; ctx.lineWidth = 1; ctx.globalAlpha = (a - .8) * 4;
            ctx.beginPath(); ctx.moveTo(-p.r * 4, 0); ctx.lineTo(p.r * 4, 0); ctx.moveTo(0, -p.r * 4); ctx.lineTo(0, p.r * 4); ctx.stroke();
        }
        ctx.restore();
    }
    function confetti(p) {
        ctx.save(); ctx.translate(p.x, p.y); ctx.rotate(p.a); ctx.fillStyle = p.c;
        ctx.fillRect(-p.r * .5, -p.r * .25 * Math.abs(Math.cos(p.a * 2)) - 1, p.r, p.r * .5 * Math.abs(Math.cos(p.a * 2)) + 2); ctx.restore();
    }

    // ── Kiểu rơi theo theme (n = số hạt trên màn rộng ~400px; màn to tự tăng theo diện tích, có trần) ──
    // Mỗi theme 1 kiểu hạt (bản tinh tế 09/12): chủ yếu hạt lấp lánh, thưa; vài theme thêm hình riêng
    var SP = function (p, t) { sparkle(p, t); };
    var KIND = {
        WINTER:    { n: 22, draw: SP, c: ['#93c5fd', '#bfdbfe', '#a5b4fc', '#7dd3fc', '#fde68a'], r: [1.2, 2.6], vy: [.25, .7] },
        XMAS:      { n: 22, draw: SP, c: ['#ffffff', '#e0f2fe', '#fde68a', '#fcd34d'], r: [1.2, 2.6], vy: [.25, .7] },             // tuyết mịn + hạt vàng
        NEWYEAR:   { n: 22, draw: SP, c: ['#fde68a', '#fcd34d', '#e2e8f0', '#f9a8d4'], r: [1.1, 2.4], vy: [.3, .8], fireworks: true }, // kim tuyến + thỉnh thoảng pháo hoa
        TET:       { n: 12, draw: function (p) { flower(p.x, p.y, p.r, p.c, p.k ? '#c2410c' : '#be185d', p.a); }, c: ['#facc15', '#fbbf24', '#f9a8d4', '#fda4af'], r: [3.5, 6.5], vy: [.45, 1] },
        WOMEN:     { n: 12, draw: function (p) { flower(p.x, p.y, p.r, p.c, '#fdf2f8', p.a); }, c: ['#f9a8d4', '#f472b6', '#c4b5fd', '#fda4af'], r: [3.5, 6], vy: [.4, .9] },
        REUNIFY:   { n: 18, draw: function (p, t) { p.k ? star(p.x, p.y, p.r * 1.6, '#ffde00', p.a) : sparkle(p, t); }, c: ['#ffde00', '#fde68a'], r: [1.4, 2.6], vy: [.3, .75] },
        NATIONAL:  { n: 16, draw: function (p, t) { p.k ? star(p.x, p.y, p.r * 1.6, '#ffde00', p.a) : sparkle(p, t); }, c: ['#ffde00', '#fde68a'], r: [1.4, 2.6], vy: [.3, .75], fireworks: true },
        MIDAUTUMN: { n: 8, up: true, draw: function (p, t) { p.k ? sparkle(p, t) : lantern(p.x, p.y, p.r, p.c); }, c: ['#f97316', '#ef4444', '#f59e0b'], r: [5, 8], vy: [.3, .7] }   // đèn lồng bay lên + đom đóm
    }[theme];
    if (!KIND) return;

    var parts = [], sparks = [];
    function spawn(initial) {
        var o = { x: rnd(0, W), y: KIND.up ? (initial ? rnd(0, H) : H + 30) : (initial ? rnd(-20, H) : -20),
                 r: rnd(KIND.r[0], KIND.r[1]), vy: rnd(KIND.vy[0], KIND.vy[1]), vx: rnd(-.25, .25), sway: rnd(0, Math.PI * 2),
                 a: rnd(0, Math.PI * 2), va: rnd(-.03, .03), c: pick(KIND.c), k: Math.random() < .3,
                 tw: rnd(1.5, 3.5), ph: rnd(0, Math.PI * 2) };
        if (theme === 'MIDAUTUMN' && o.k) { o.c = '#fde68a'; o.r = rnd(1.2, 2); }   // đom đóm
        return o;
    }
    function fill() {
        var want = Math.min(Math.round(KIND.n * Math.max(1, (W * H) / (400 * 800))), KIND.n * 3);
        while (parts.length < want) parts.push(spawn(true));
        if (parts.length > want) parts.length = want;
    }
    // Pháo hoa (Năm mới): thỉnh thoảng 1 chùm ở nửa trên
    function burst() {
        var x = rnd(W * .15, W * .85), y = rnd(H * .12, H * .4), c = theme === 'NATIONAL' ? pick(['#ffde00', '#ef4444', '#fde68a']) : pick(KIND.c);
        for (var i = 0; i < 28; i++) { var a = i / 28 * Math.PI * 2, s = rnd(1.2, 2.8); sparks.push({ x: x, y: y, vx: Math.cos(a) * s, vy: Math.sin(a) * s, life: 1, c: c }); }
    }

    var raf = 0, last = 0, acc = 0, nextBurst = 0, running = false, fading = false, dead = false;
    // Gỡ hẳn: canvas ra khỏi trang + bỏ nghe visibilitychange — trước đây app từ nền quay lại thì play() chạy lại
    // vòng vẽ 30 khung/giây trên canvas đã gỡ, mãi tới khi rời trang (tốn pin). Bật lại trong Cài đặt có hiệu lực từ trang sau.
    function kill() {
        dead = true; pause();
        if (cv.parentNode) cv.parentNode.removeChild(cv);
        document.removeEventListener('visibilitychange', onVis);
    }
    function frame(t) {
        if (dead) return;
        // NV vừa tắt trong Cài đặt (class theme-fx-off) -> dừng hẳn, gỡ canvas
        if (document.documentElement.classList.contains('theme-fx-off')) { kill(); return; }
        raf = requestAnimationFrame(frame);
        // Hết thời gian rơi HR đặt (theme-fx-done): ngừng sinh hạt mới, canvas mờ dần 1.5s (cùng nhịp lớp hạt CSS) rồi gỡ
        var ending = document.documentElement.classList.contains('theme-fx-done');
        if (ending && !fading) {
            fading = true; cv.style.transition = 'opacity 1.5s ease'; cv.style.opacity = '0';
            setTimeout(kill, 1600);
        }
        if (!last) last = t;
        acc += t - last; last = t;
        if (acc < FRAME_MS) return;                                  // giới hạn 30 khung/giây
        var k = Math.min(3, acc / 16.7); acc = 0;                    // tốc độ theo thời gian thật (k = 1 ở 60Hz)
        var ts = t / 1000;
        ctx.clearRect(0, 0, W, H);
        for (var i = 0; i < parts.length; i++) {
            var p = parts[i];
            p.sway += .03 * k; p.a += p.va * k;
            p.x += (p.vx + Math.sin(p.sway) * .35) * k;
            p.y += (KIND.up ? -p.vy : p.vy) * k;
            if ((KIND.up && p.y < -30) || (!KIND.up && p.y > H + 30) || p.x < -30 || p.x > W + 30) {
                if (ending) { parts.splice(i--, 1); continue; }
                parts[i] = spawn(false); continue;
            }
            KIND.draw(p, ts);
        }
        if (KIND.fireworks) {
            if (!ending && t > nextBurst) { burst(); nextBurst = t + rnd(3500, 6000); }
            for (var j = sparks.length - 1; j >= 0; j--) {
                var s = sparks[j]; s.x += s.vx * k; s.y += s.vy * k; s.vy += .035 * k; s.vx *= Math.pow(.985, k); s.life -= .014 * k;
                if (s.life <= 0) { sparks.splice(j, 1); continue; }
                ctx.globalAlpha = s.life; ctx.fillStyle = s.c; ctx.beginPath(); ctx.arc(s.x, s.y, 2, 0, Math.PI * 2); ctx.fill(); ctx.globalAlpha = 1;
            }
        }
    }
    function play() { if (running || dead) return; running = true; last = 0; acc = 0; raf = requestAnimationFrame(frame); }
    function pause() { running = false; cancelAnimationFrame(raf); }
    function onVis() { document.hidden ? pause() : play(); }

    function start() {
        size(); fill();
        document.body.appendChild(cv);
        window.addEventListener('resize', function () { size(); if (!document.documentElement.classList.contains('theme-fx-done')) fill(); });
        // App chạy nền / chuyển tab: dừng hẳn; quay lại thì chạy tiếp
        document.addEventListener('visibilitychange', onVis);
        if (!document.hidden) play();
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
