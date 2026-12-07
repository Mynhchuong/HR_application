package com.samho.mysamho;

import android.Manifest;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.provider.MediaStore;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanner;
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Toast;
import android.widget.TextView;
import androidx.appcompat.app.AlertDialog;
import android.content.DialogInterface;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.webkit.WebResourceResponse;
import android.net.NetworkInfo;
import android.view.View;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.graphics.drawable.Drawable;
import java.io.InputStream;
import java.util.Random;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.widget.ProgressBar;
import android.webkit.DownloadListener;
import android.app.DownloadManager;
import android.os.Environment;
import android.webkit.URLUtil;
import android.webkit.CookieManager;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Matrix;
import androidx.exifinterface.media.ExifInterface;

import androidx.activity.EdgeToEdge;
import androidx.activity.OnBackPressedCallback;
import androidx.annotation.Nullable;
import androidx.appcompat.app.AppCompatActivity;
import androidx.biometric.BiometricManager;
import androidx.biometric.BiometricPrompt;
import androidx.core.app.ActivityCompat;
import androidx.core.content.ContextCompat;
import androidx.core.content.FileProvider;
import androidx.core.graphics.Insets;
import androidx.core.view.ViewCompat;
import androidx.core.view.WindowInsetsCompat;

import java.io.BufferedReader;
import java.io.File;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import org.json.JSONObject;

public class MainActivity extends AppCompatActivity {

    private WebView webView;
    private NativeUi nativeUi;   // thông báo/xác nhận giao diện gốc cho web (NativeUi.java)
    private androidx.swiperefreshlayout.widget.SwipeRefreshLayout swipeRefresh;   // kéo xuống để tải lại
    private LinearLayout layoutNoInternet;
    private View layoutSplash;
    private View splashGroup, splashDisc;
    private android.widget.ImageView splashRingDark, splashRingRed, splashS, splashIconS;
    private android.widget.TextView splashName;
    /// Mốc hoạt ảnh mở màn chạy xong — trang web tải nhanh hơn thì chờ nốt, đừng cắt ngang.
    private long splashIntroEndsAt = 0L;
    private boolean splashAnimStarted = false;
    private Button btnRetry;
    private ProgressBar progressBar;
    // 2 domain khác nhau, path case KHÁC NHAU (xác nhận thật 2026-10-30) — sa1-hanaro (wifi nội bộ
    // công ty) dùng "hr_Web" (h thường, W hoa); hr.esamho.com (4G/wifi ngoài) dùng "HR_Web" (hoa hết).
    // Apache phía server phân biệt hoa/thường, sai case là "Forbidden" ngay — ĐỪNG tự ý đồng bộ 2 cái
    // này về cùng 1 kiểu case, chúng CỐ Ý khác nhau.
    // Khai ở WidgetData để widget (chạy tiến trình nền, không thấy Activity) dùng CHUNG đúng 2
    // địa chỉ này — trước đây mỗi bên giữ 1 bản, đổi địa chỉ là quên mất 1 bên.
    private static final String INTERNAL_BASE_URL = WidgetData.INTERNAL_BASE;
    private static final String EXTERNAL_BASE_URL = WidgetData.EXTERNAL_BASE;
    private String selectedBaseUrl = INTERNAL_BASE_URL; // Mặc định là mạng nội bộ; thật sự chọn bằng autoSelectNetworkAndStart()
    private ConnectivityManager.NetworkCallback networkCallback;   // tự tải lại khi có mạng trở lại
    private volatile boolean autoSelecting = false;                // chặn chạy chồng nhiều lần dò mạng
    private boolean reloadOnRetry = true;                          // false sau lỗi HTTP (404/502/504): thử lại phải về trang chủ, không reload trang lỗi
    private boolean versionChecked = false;                        // hỏi phiên bản 1 lần, SAU khi đã chọn mạng (4G phải hỏi địa chỉ ngoài)
    private static final long SPLASH_TIMEOUT_MS = 20000;
    // Màn chào che cả WebView lẫn thanh tiến trình -> trang treo (4G chập chờn) thì NV chỉ thấy màn chào mãi.
    // Quá 20s mà trang chưa tải xong -> dừng, hiện màn "Thử lại" (iOS tự hết hạn 60s nên không bị).
    private final Runnable splashWatchdog = () -> {
        if (isFinishing() || isDestroyed() || webView == null || layoutSplash == null) return;
        if (layoutSplash.getVisibility() == View.GONE || webView.getProgress() >= 100) return;
        webView.stopLoading();
        reloadOnRetry = false;
        // Phân biệt mạng kém với WebView của máy hỏng: renderer chưa từng chạy mà server vẫn trả lời -> lỗi máy
        final boolean noRenderer = webView.getWebViewRenderProcess() == null;
        final String base = selectedBaseUrl;
        new Thread(() -> {
            boolean serverOk = noRenderer && probeServer(base);
            runOnUiThread(() -> { if (serverOk) showWebViewBroken(); else showNoInternetLayout(); });
        }).start();
    };

    // WebView của máy hỏng (07/12/2026, Xiaomi): máy tự cập nhật "Android System WebView" nhưng hệ thống vẫn chạy
    // bản cũ đã bị xoá -> bộ hiển thị web crash ngay khi mở, mọi app dùng WebView đều treo. App không tự sửa được
    // (Android cấm app khởi động lại máy) -> hiện hướng dẫn công nhân tự khởi động lại máy, khỏi lên phòng IT.
    private boolean webViewBroken = false;
    private static final String PREF_APP = "mysamho_app";
    private static final long RENDER_CRASH_WINDOW_MS = 120000;
    private ValueCallback<Uri[]> mFilePathCallback;
    private WebChromeClient.FileChooserParams mPendingChooserParams;
    private Uri mCameraPhotoUri;
    private boolean mCameraCaptureIsPhoto;
    private static final int FILE_CHOOSER_RESULT_CODE = 100;
    private static final int CAMERA_PERMISSION_REQUEST_CODE = 101;
    private static final int NOTIFICATION_PERMISSION_REQUEST_CODE = 102;
    private static final int AUDIO_PERMISSION_REQUEST_CODE = 103;
    private String pendingLinkAction = null; // từ FCM notification tap
    // Đường dẫn tương đối cần mở thẳng khi vào app (vd "/Leave/LeaveMyRequests").
    // Dùng chung cho nút tắt giữ icon app VÀ thông báo đẩy muốn nhảy đúng màn hình.
    private String pendingOpenPath = null;
    private String pendingNotiId = null;
    private boolean pendingVideoCaptureAfterPermission = false;

    // Đăng nhập vân tay/Face Unlock (xem BiometricCredentialHelper.java) — credentials từ Login.cshtml
    // CHƯA chắc đúng (có thể login sai), chỉ lưu thật khi handleBiometricLoginState xác nhận điều
    // hướng kế tiếp không còn là trang Login (= thành công). Chỉ tự thử sinh trắc học 1 lần/phiên app.
    private String pendingCredEmpcd;
    private String pendingCredPassword;
    private boolean hasTriedBiometricLogin = false;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        EdgeToEdge.enable(this);
        setContentView(R.layout.activity_main);
        ViewCompat.setOnApplyWindowInsetsListener(findViewById(R.id.main), (v, insets) -> {
            Insets systemBars = insets.getInsets(WindowInsetsCompat.Type.systemBars());
            v.setPadding(systemBars.left, systemBars.top, systemBars.right, systemBars.bottom);
            return insets;
        });

        // Bật remote debug cho WebView (chrome://inspect qua cáp USB) — cần để soi trực tiếp
        // console/network lúc bug "load liên tục" xảy ra thật trên máy NV, thay vì đoán qua video
        // (điều tra 2026-10-03). Không ảnh hưởng NV bình thường — chỉ dùng được khi cắm cáp USB vào
        // máy tính đã bật USB debugging, không có cách nào kích hoạt từ xa/không cắm dây.
        // Bảo mật 2026-11-21: chỉ bật ở bản debug. Bản phát hành bật thì ai cầm máy NV đang mở khoá + cắm cáp
        // là đọc được cookie đăng nhập qua chrome://inspect. Cần soi máy thật thì cài bản debug.
        WebView.setWebContentsDebuggingEnabled(isAppDebuggable());

        createNotificationChannel();
        requestNotificationPermission();
        // checkAppVersion() chuyển xuống autoSelectNetworkAndStart: gọi ở đây thì selectedBaseUrl vẫn là địa chỉ nội bộ,
        // trên 4G bị 403 -> Android dùng 4G không bao giờ bị ép cập nhật (07/12/2026)

        webView = findViewById(R.id.webView);
        // Nền WebView = nền xám nhạt của trang (#f5f5f5): chuyển trang không còn chớp trắng (2026-11-20)
        webView.setBackgroundColor(android.graphics.Color.parseColor("#F5F5F5"));
        layoutNoInternet = findViewById(R.id.layoutNoInternet);
        layoutSplash   = findViewById(R.id.layoutSplash);
        splashGroup    = findViewById(R.id.splashGroup);
        splashDisc     = findViewById(R.id.splashDisc);
        splashRingDark = findViewById(R.id.splashRingDark);
        splashRingRed  = findViewById(R.id.splashRingRed);
        splashS        = findViewById(R.id.splashS);
        splashIconS    = findViewById(R.id.splashIconS);
        splashName     = findViewById(R.id.splashName);
        startSplashAnimation();
        btnRetry = findViewById(R.id.btnRetry);
        progressBar = findViewById(R.id.progressBar);

        btnRetry.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                // WebView đã hỏng thì không dùng lại được -> mở lại màn hình từ đầu
                if (webViewBroken) { restartActivity(); return; }
                checkNetworkAndLoadUrl();
            }
        });
        registerNetworkRecovery();
        
        // Cấu hình WebView
        WebSettings webSettings = webView.getSettings();
        webSettings.setJavaScriptEnabled(true);
        webSettings.setDomStorageEnabled(true);
        webSettings.setMediaPlaybackRequiresUserGesture(false);
        webSettings.setAllowFileAccess(true);
        // 2026-10-30: đã thử đổi sang "giữ UA gốc + nối hậu tố" (nghi ngờ UA thay hẳn bị 1 WAF chặn),
        // nhưng test thật cho kết quả NGƯỢC LẠI — bản 10.1/10.2 (UA thay hẳn, như dòng dưới) chạy ổn
        // định trên wifi ngoài, còn bản UA-nối-thêm mới bị "Forbidden" trên đúng wifi đó. Hoàn tác về
        // UA gốc đã xác nhận ổn định — KHÔNG đổi lại thành nối thêm nữa trừ khi có bằng chứng mới rõ
        // ràng hơn (xem lịch sử chat 2026-10-30 nếu cần tra lại).
        webSettings.setUserAgentString("MySamhoMobile/Android");
        webSettings.setTextZoom(100);
        webSettings.setUseWideViewPort(true);
        webSettings.setLoadWithOverviewMode(true);
        webSettings.setSupportZoom(false);
        webSettings.setBuiltInZoomControls(false);
        webSettings.setDisplayZoomControls(false);

        // Lưu link_action + noti_id từ notification tap (nếu có)
        pendingLinkAction = getIntent().getStringExtra("link_action");
        pendingNotiId     = getIntent().getStringExtra("noti_id");
        pendingOpenPath   = getIntent().getStringExtra("open_path");
        if (pendingLinkAction != null) {
            pendingOpenPath = goPath(pendingLinkAction, getIntent().getStringExtra("target"), pendingNotiId);
            pendingLinkAction = null;
            pendingNotiId     = null;
        }

        // Expose FCM token to web app via Android.getFcmToken()
        nativeUi = new NativeUi(this, webView);
        setupPullToRefresh();
        webView.addJavascriptInterface(new WebAppInterface(this), "Android");
        
        webView.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
                return request.isForMainFrame() && openOutsideIfForeign(request.getUrl());
            }

            @SuppressWarnings("deprecation")
            @Override
            public void onReceivedError(WebView view, int errorCode, String description, String failingUrl) {
                super.onReceivedError(view, errorCode, description, failingUrl);
                if (!isFinishing() && !isDestroyed()) {
                    runOnUiThread(() -> showNoInternetLayout());
                }
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                super.onReceivedError(view, request, error);
                if (request.isForMainFrame() && !isFinishing() && !isDestroyed()) {
                    reloadOnRetry = true;
                    runOnUiThread(() -> showNoInternetLayout());
                }
            }

            // Trang chính trả 404/502/504 (server/route lỗi) -> WebView chỉ hiện TRẮNG, không có lỗi mạng nên
            // onReceivedError không bắn. Hiện màn thử lại thay vì để NV nhìn trang trắng. KHÔNG xử lý 503 (trang
            // "Đang bảo trì" có nội dung riêng) và 500 (trang lỗi của app).
            @Override
            public void onReceivedHttpError(WebView view, WebResourceRequest request, WebResourceResponse errorResponse) {
                super.onReceivedHttpError(view, request, errorResponse);
                if (request.isForMainFrame() && errorResponse != null && !isFinishing() && !isDestroyed()) {
                    int sc = errorResponse.getStatusCode();
                    if (sc == 404 || sc == 502 || sc == 504) {
                        reloadOnRetry = false;
                        runOnUiThread(() -> showNoInternetLayout());
                    }
                }
            }

            // Renderer WebView crash (thường do trang nặng JS/ảnh trên máy ít RAM) — mặc định
            // Android (targetSdk >= 26) sẽ KILL LUÔN CẢ APP nếu không override cái này, khiến
            // app tự tắt/bật lại và trông như "tự load lại liên tục". Xử lý tại chỗ: bỏ WebView
            // cũ (đã crash, không dùng lại được), tạo lại và load lại URL hiện tại, không kill app.
            @Override
            public boolean onRenderProcessGone(WebView view, android.webkit.RenderProcessGoneDetail detail) {
                if (view != webView) return false;
                // Crash lại trong vòng 2 phút -> không phải crash lẻ do thiếu RAM mà WebView của máy hỏng:
                // mở lại chỉ lặp vô hạn (trông như tải mãi) -> dừng, hướng dẫn khởi động lại máy
                // Chỉ đếm khi app đang mở trước mặt NV: MIUI hay giết renderer lúc app chạy nền để lấy RAM -> không phải máy hỏng
                boolean fg = getLifecycle().getCurrentState().isAtLeast(androidx.lifecycle.Lifecycle.State.RESUMED);
                android.content.SharedPreferences sp = getSharedPreferences(PREF_APP, Context.MODE_PRIVATE);
                long now = System.currentTimeMillis(), last = sp.getLong("render_gone_at", 0);
                if (fg) sp.edit().putLong("render_gone_at", now).apply();
                if (fg && now - last < RENDER_CRASH_WINDOW_MS) {
                    if (view.getParent() instanceof android.view.ViewGroup) ((android.view.ViewGroup) view.getParent()).removeView(view);
                    view.destroy();
                    webView = null;
                    showWebViewBroken();
                    return true;
                }
                // WebView đã crash, không dùng lại được nữa (kể cả gọi recreate() vì webView.saveState
                // sẽ không lưu được gì từ 1 WebView đã chết → dễ ra màn hình trắng). An toàn nhất là
                // restart sạch từ đầu, không mang theo savedInstanceState cũ.
                android.content.Intent restartIntent = new Intent(MainActivity.this, MainActivity.class);
                finish();
                startActivity(restartIntent);
                return true;
            }

            @Override
            public void onPageFinished(WebView view, String url) {
                if (swipeRefresh != null) swipeRefresh.setRefreshing(false);
                super.onPageFinished(view, url);
                dismissSplash();
                if (url != null && url.startsWith("http"))
                    getSharedPreferences(PREF_APP, Context.MODE_PRIVATE).edit().remove("render_gone_at").apply();
                // Nếu user tap notification khi app đang tắt → navigate tới trang thông báo sau khi load xong
                // (Trước đây chỗ này điều hướng sang /Notification sau khi trang chủ tải xong.
                //  Giờ thông báo đã được đổi thành pendingOpenPath ngay ở onCreate và mở THẲNG
                //  trang đích, không ghé trang chủ nữa — xem goPath.)
                // Nhận diện trang Đăng nhập bằng NỘI DUNG TRANG, không dựa vào URL — sau khi đăng
                // xuất, server trả trang Đăng nhập ngay tại .../HR_Web, URL không chứa
                // "/Account/Login" nên cách so chuỗi cũ luôn sai (xác minh bằng log máy thật iOS
                // 2026-11-13; Android dùng chung web nên dính y hệt).
                view.evaluateJavascript(
                        "(document.querySelector('.login-body form') && document.getElementById('passwordInput')) ? 1 : 0",
                        value -> {
                            boolean isLogin = "1".equals(value);
                            handleBiometricLoginState(isLogin);
                            injectBioState();
                            // Đang ở trang đăng nhập thì chưa có phiên, gọi /Widget/Data cũng 302;
                            // chỉ làm mới khi đã vào được bên trong.
                            if (!isLogin) {
                                // Chép cookie phiên ra chỗ dùng chung TRƯỚC khi bảo widget làm mới
                                // — widget chạy luồng nền, không tự đọc CookieManager được.
                                // Đọc ở đây là luồng chính, WebView chắc chắn đã sẵn sàng.
                                try {
                                    WidgetData.saveCookie(MainActivity.this, selectedBaseUrl,
                                            CookieManager.getInstance().getCookie(selectedBaseUrl));
                                } catch (Exception ignored) {}
                                MySamhoWidgetProvider.requestRefresh(MainActivity.this);
                            }
                        });
            }
        });
        
        webView.setWebChromeClient(new WebChromeClient() {
            // alert()/confirm()/prompt() của web: hộp thoại Material thay hộp mặc định "Trang tại http://... cho biết"
            @Override
            public boolean onJsAlert(WebView view, String url, String message, android.webkit.JsResult result) {
                return nativeUi.jsAlert(message, result);
            }

            @Override
            public boolean onJsConfirm(WebView view, String url, String message, android.webkit.JsResult result) {
                return nativeUi.jsConfirm(message, result);
            }

            @Override
            public boolean onJsPrompt(WebView view, String url, String message, String defaultValue,
                                      android.webkit.JsPromptResult result) {
                return nativeUi.jsPrompt(message, defaultValue, result);
            }

            @Override
            public void onProgressChanged(WebView view, int newProgress) {
                if (isFinishing() || isDestroyed()) return;
                runOnUiThread(() -> {
                    if (newProgress == 100) {
                        progressBar.setVisibility(View.GONE);
                    } else {
                        progressBar.setVisibility(View.VISIBLE);
                        progressBar.setProgress(newProgress);
                    }
                });
            }

            @Override
            public boolean onShowFileChooser(WebView webView, ValueCallback<Uri[]> filePathCallback, FileChooserParams fileChooserParams) {
                if (mFilePathCallback != null) {
                    mFilePathCallback.onReceiveValue(null);
                }
                mFilePathCallback = filePathCallback;
                mPendingChooserParams = fileChooserParams;

                boolean isCapture = fileChooserParams.isCaptureEnabled();
                boolean acceptsImage = mimeTypesAccept(fileChooserParams, "image/");
                boolean acceptsVideo = mimeTypesAccept(fileChooserParams, "video/");

                if (isCapture) {
                    // Site yêu cầu mở camera trực tiếp → hỏi user chụp ảnh hay quay phim
                    if (checkCameraPermission()) {
                        showCameraOptionDialog();
                    } else {
                        requestCameraPermission();
                    }
                } else if (acceptsImage || acceptsVideo) {
                    // Web cho phép ảnh/video → hỏi rõ Chụp ảnh / Quay phim / Chọn từ thư viện
                    showMediaSourceDialog(acceptsImage, acceptsVideo);
                } else {
                    // Pick từ gallery/file
                    try {
                        startActivityForResult(fileChooserParams.createIntent(), FILE_CHOOSER_RESULT_CODE);
                    } catch (Exception e) {
                        mFilePathCallback = null;
                        return false;
                    }
                }
                return true;
            }
        });

        // Hỗ trợ tải file (Phiếu lương, tài liệu...)
        webView.setDownloadListener(new DownloadListener() {
            @Override
            public void onDownloadStart(String url, String userAgent, String contentDisposition, String mimetype, long contentLength) {
                try {
                    DownloadManager.Request request = new DownloadManager.Request(Uri.parse(url));
                    request.setMimeType(mimetype);
                    String cookies = CookieManager.getInstance().getCookie(url);
                    request.addRequestHeader("cookie", cookies);
                    request.addRequestHeader("User-Agent", userAgent);
                    request.setDescription("Đang tải file từ HR Samho...");
                    request.setTitle(URLUtil.guessFileName(url, contentDisposition, mimetype));
                    request.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
                    request.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, URLUtil.guessFileName(url, contentDisposition, mimetype));
                    
                    DownloadManager dm = (DownloadManager) getSystemService(DOWNLOAD_SERVICE);
                    dm.enqueue(request);
                    Toast.makeText(getApplicationContext(), "Đang tải xuống...", Toast.LENGTH_SHORT).show();
                } catch (Exception e) {
                    Toast.makeText(getApplicationContext(), "Không thể tải file: " + e.getMessage(), Toast.LENGTH_LONG).show();
                }
            }
        });
        
        // Load trang web
        if (savedInstanceState != null) {
            // Xoay máy / recreate — onRestoreInstanceState sẽ restore lại WebView history
            // Khôi phục baseUrl đã chọn (nếu có)
            String savedBase = savedInstanceState.getString("selected_base_url");
            if (savedBase != null) selectedBaseUrl = savedBase;
            layoutNoInternet.setVisibility(View.GONE);
            webView.setVisibility(View.VISIBLE);
        } else if (isNetworkAvailable()) {
            autoSelectNetworkAndStart(false);
        } else {
            showNoInternetLayout();
        }

        // Xử lý nút Back của điện thoại
        getOnBackPressedDispatcher().addCallback(this, new OnBackPressedCallback(true) {
            @Override
            public void handleOnBackPressed() {
                if (webView != null && webView.canGoBack()) {
                    webView.goBack();
                } else {
                    setEnabled(false); 
                    getOnBackPressedDispatcher().onBackPressed();
                }
            }
        });
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        String openPath = intent.getStringExtra("open_path");
        if (openPath != null && webView != null && selectedBaseUrl != null) {
            webView.loadUrl(selectedBaseUrl + openPath);
            return;
        }
        String linkAction = intent.getStringExtra("link_action");
        if (linkAction != null && webView != null && selectedBaseUrl != null) {
            webView.loadUrl(selectedBaseUrl
                    + goPath(linkAction, intent.getStringExtra("target"), intent.getStringExtra("noti_id")));
        }
    }

    /**
     * Đường dẫn nhảy THẲNG tới màn hình của thông báo vừa bấm.
     *
     * Bảng đổi mã -> trang nằm ở server (NotificationController.Go bên HR_web), app chỉ ghép tham
     * số. Chép bảng đó sang iOS + Android nữa là thành 3 bản, sửa 1 chỗ quên 2 chỗ; mà app đã phát
     * hành rồi thì không sửa lại được ngay.
     */
    private static String goPath(String linkAction, String target, String notiId) {
        StringBuilder sb = new StringBuilder("/Notification/Go?action=");
        sb.append(android.net.Uri.encode(linkAction == null ? "" : linkAction));
        if (target != null && !target.isEmpty()) sb.append("&target=").append(android.net.Uri.encode(target));
        if (notiId != null && !notiId.isEmpty()) sb.append("&noti=").append(android.net.Uri.encode(notiId));
        return sb.toString();
    }

    // Nút "Thử lại" và tự động khi có mạng trở lại: dò lại mạng nội bộ/ngoài (đổi wifi công ty <-> 4G thì chọn lại
    // đúng địa chỉ), rồi tải lại. Lỗi mạng giữa chừng thì reload đúng trang đang xem; lỗi HTTP thì về trang chủ.
    private void checkNetworkAndLoadUrl() {
        if (isNetworkAvailable()) {
            autoSelectNetworkAndStart(reloadOnRetry);
        } else {
            showNoInternetLayout();
        }
    }

    // Thay cho hộp thoại bắt NV chọn "Mạng nội bộ / Mạng ngoài" mỗi lần mở app: tự dò. Đang dùng 4G/5G thì chắc chắn là
    // mạng ngoài (khỏi chờ); đang wifi/mạng khác thì thử chạm địa chỉ nội bộ (tối đa 3 giây), được thì dùng nội bộ,
    // không thì dùng mạng ngoài. KHÔNG ghi nhớ lâu dài vì NV hay đổi qua lại giữa wifi công ty và mạng nhà.
    private void autoSelectNetworkAndStart(final boolean keepPageIfSame) {
        if (autoSelecting) return;
        autoSelecting = true;
        new Thread(() -> {
            boolean internal;
            try {
                internal = !isOnMobileData() && checkInternalNetwork();
            } catch (Exception e) {
                internal = false;
            }
            final String base = internal ? INTERNAL_BASE_URL : EXTERNAL_BASE_URL;
            runOnUiThread(() -> {
                autoSelecting = false;
                if (isFinishing() || isDestroyed() || webView == null) return;
                boolean changed = !base.equals(selectedBaseUrl);
                selectedBaseUrl = base;
                layoutNoInternet.setVisibility(View.GONE);
                webView.setVisibility(View.VISIBLE);
                String cur = webView.getUrl();
                boolean hasPage = cur != null && cur.startsWith("http");
                if (pendingOpenPath != null) {
                    // Mở THẲNG trang đích, không ghé trang chủ rồi mới nhảy — tránh nháy 2 lần và
                    // tránh tải thừa cả trang chủ trên mạng xưởng vốn đã chậm.
                    String target = selectedBaseUrl + pendingOpenPath;
                    pendingOpenPath = null;
                    webView.loadUrl(target);
                } else if (keepPageIfSame && !changed && hasPage) {
                    webView.reload();
                } else {
                    webView.loadUrl(selectedBaseUrl);
                }
                armSplashWatchdog();
                if (!versionChecked) { versionChecked = true; checkAppVersion(); }
            });
        }).start();
    }

    private void armSplashWatchdog() {
        if (webView == null) return;
        webView.removeCallbacks(splashWatchdog);
        webView.postDelayed(splashWatchdog, SPLASH_TIMEOUT_MS);
    }

    private boolean isOnMobileData() {
        ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        if (cm == null) return false;
        Network n = cm.getActiveNetwork();
        if (n == null) return false;
        NetworkCapabilities caps = cm.getNetworkCapabilities(n);
        return caps != null
                && caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)
                && !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                && !caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET);
    }

    // Có mạng trở lại lúc đang hiện màn "không kết nối" -> tự tải lại, không bắt NV bấm "Thử lại".
    private void registerNetworkRecovery() {
        ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        if (cm == null) return;
        networkCallback = new ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(Network network) {
                runOnUiThread(() -> {
                    if (isFinishing() || isDestroyed() || layoutNoInternet == null) return;
                    if (layoutNoInternet.getVisibility() == View.VISIBLE && !webViewBroken) checkNetworkAndLoadUrl();
                });
            }
        };
        try {
            cm.registerNetworkCallback(
                    new NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET).build(),
                    networkCallback);
        } catch (Exception e) {
            networkCallback = null;   // không đăng ký được thì vẫn còn nút "Thử lại" thủ công
        }
    }

    private boolean checkInternalNetwork() {
        try {
            java.net.URL url = new java.net.URL(INTERNAL_BASE_URL);
            java.net.HttpURLConnection conn = (java.net.HttpURLConnection) url.openConnection();
            conn.setConnectTimeout(3000);
            conn.setReadTimeout(3000);
            // TRƯỚC ĐÂY dùng HEAD — server IIS này CHẶN HẲN method HEAD cho route /hr_Web (trả về 405
            // Method Not Allowed, xác nhận thật qua curl 2026-10-30: "Allow: GET, POST"). Cùng lúc với
            // fix "code < 500" -> "chỉ nhận 2xx" (sửa trước đó trong ngày), 405 bị coi là thất bại ->
            // app tưởng KHÔNG ở mạng nội bộ dù đang đứng đúng wifi công ty, chuyển nhầm sang link ngoài
            // hr.esamho.com -> domain đó không phải lúc nào cũng phân giải được trên wifi nội bộ -> ra
            // "Không kết nối được máy chủ" (bug thật 2026-10-30, tự gây ra bởi lần sửa HEAD->chỉ nhận
            // 2xx trước đó, chưa biết server chặn HEAD). Đổi sang GET — xác nhận GET trả 200 OK bình
            // thường qua curl.
            conn.setRequestMethod("GET");
            int code = conn.getResponseCode();
            conn.disconnect();
            // TRƯỚC ĐÂY "code < 500" coi cả 403/404 là "đang ở mạng nội bộ" — nếu sa1-hanaro.esamho.com
            // vẫn with tới được từ bên ngoài (chỉ bị server từ chối 403) thì app chọn NHẦM sang mạng
            // nội bộ, tải trang đó từ ngoài công ty -> bị chính server từ chối -> hiện "Forbidden". Chỉ
            // coi là nội bộ thật khi server trả lời THÀNH CÔNG (2xx) — 403/404/301... đều KHÔNG tính.
            return code >= 200 && code < 300;
        } catch (Exception e) {
            return false;
        }
    }

    private void startApp() {
        layoutNoInternet.setVisibility(View.GONE);
        webView.setVisibility(View.VISIBLE);
        webView.loadUrl(selectedBaseUrl);
    }

    private void showNoInternetLayout() {
        if (swipeRefresh != null) swipeRefresh.setRefreshing(false);
        if (webView != null) webView.setVisibility(View.GONE);
        layoutNoInternet.setVisibility(View.VISIBLE);
        if (!webViewBroken) {
            ((TextView) findViewById(R.id.txtNoInternet)).setText("Không kết nối được máy chủ. Vui lòng kiểm tra internet/wifi rồi thử lại.\nCannot connect. Please check your connection and try again.");
            findViewById(R.id.txtRestartSteps).setVisibility(View.GONE);
        }
        dismissSplash();
    }

    private void showWebViewBroken() {
        if (isFinishing() || isDestroyed()) return;
        webViewBroken = true;
        ((TextView) findViewById(R.id.txtNoInternet)).setText("Điện thoại cần KHỞI ĐỘNG LẠI để mở My Samho\n(máy vừa tự cập nhật, chưa xong)\n\nPlease RESTART your phone to open My Samho");
        findViewById(R.id.txtRestartSteps).setVisibility(View.VISIBLE);
        btnRetry.setText("Đã khởi động lại — Mở lại");
        showNoInternetLayout();
    }

    private void restartActivity() {
        Intent i = new Intent(MainActivity.this, MainActivity.class);
        finish();
        startActivity(i);
    }

    // Server có trả lời không (bất kỳ mã HTTP nào) — dùng để biết lỗi do mạng hay do WebView của máy
    private boolean probeServer(String base) {
        try {
            HttpURLConnection conn = (HttpURLConnection) new URL(base).openConnection();
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(5000);
            conn.setRequestMethod("GET");
            conn.getResponseCode();
            conn.disconnect();
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    // Che khoảng trắng chớp giữa lúc WebView bắt đầu tải và trang Home vẽ xong lần đầu (yêu cầu tối
    // ưu UX 2026-10-26, cùng cơ chế với iOS ViewController.showSplash/dismissSplash). Idempotent —
    // gọi lại nhiều lần (onPageFinished bắn mỗi lần điều hướng) không sao vì đã GONE từ lần đầu.
    // ── Màn chào mở app (mẫu duyệt 2026-11-20, khớp iOS + loading web) ─────────────────────
    // Khối đỏ chữ S (icon app) đứng sẵn giữa màn hình → chữ S tự viết lại → logo "thở" + ánh đỏ toả →
    // tên My SAMHO trượt lên → thoát: icon phóng nhẹ + mờ, trang app hiện ra từ phía sau.
    // Thay chuỗi cũ icon→đĩa đen→vòng→vòng đỏ (6 mốc postDelayed rời nhau, máy chậm lệch nhịp → giật,
    // và bay logo tới chỗ logo trang Đăng nhập — người đã đăng nhập vào thẳng Trang chủ nên bay tới chỗ trống).
    private SplashStrokeView splashStroke;
    private View splashGlow;
    private static final android.view.animation.Interpolator EASE_SOFT =
            new android.view.animation.PathInterpolator(0.32f, 0.72f, 0f, 1f);

    /** Chữ S vẽ bằng NÉT (đường giống hệt SVG loading web, hệ toạ độ 1024) — để làm hiệu ứng tự viết. */
    static class SplashStrokeView extends View {
        private final android.graphics.Path base = new android.graphics.Path();
        private final android.graphics.Path seg = new android.graphics.Path();
        private final android.graphics.Paint paint = new android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG);
        private android.graphics.PathMeasure pm;
        private float from = 0f, to = 1f;
        SplashStrokeView(Context c) {
            super(c);
            base.moveTo(690, 238);
            base.cubicTo(600, 200, 430, 205, 410, 315);
            base.cubicTo(395, 400, 470, 440, 540, 474);
            base.cubicTo(625, 515, 668, 560, 650, 640);
            base.cubicTo(628, 740, 425, 772, 300, 690);
            paint.setColor(0xFFFFFFFF);
            paint.setStyle(android.graphics.Paint.Style.STROKE);
            paint.setStrokeCap(android.graphics.Paint.Cap.ROUND);
            paint.setStrokeJoin(android.graphics.Paint.Join.ROUND);
        }
        @Override protected void onSizeChanged(int w, int h, int ow, int oh) {
            float k = w / 1024f;
            android.graphics.Path scaled = new android.graphics.Path(base);
            android.graphics.Matrix m = new android.graphics.Matrix(); m.setScale(k, k);
            scaled.transform(m);
            pm = new android.graphics.PathMeasure(scaled, false);
            paint.setStrokeWidth(96 * k);
        }
        void setRange(float a, float b) { from = a; to = b; invalidate(); }
        @Override protected void onDraw(android.graphics.Canvas c) {
            if (pm == null || to <= from) return;
            float len = pm.getLength();
            seg.reset();
            pm.getSegment(from * len, to * len, seg, true);
            c.drawPath(seg, paint);
        }
    }

    private void startSplashAnimation() {
        if (splashGroup == null) return;
        final float d = getResources().getDisplayMetrics().density;
        final int side = Math.round(108 * d);

        // Nhóm logo rộng ra 216dp để ánh đỏ toả không bị cắt; bỏ các hình cũ (vòng, chữ S logo công ty)
        android.view.ViewGroup.LayoutParams gp = splashGroup.getLayoutParams();
        gp.width = Math.round(216 * d); gp.height = Math.round(216 * d);
        splashGroup.setLayoutParams(gp);
        if (splashGroup instanceof android.view.ViewGroup) ((android.view.ViewGroup) splashGroup).setClipChildren(false);
        for (View v : new View[]{ splashIconS, splashRingDark, splashRingRed, splashS }) if (v != null) v.setVisibility(View.GONE);

        // Ánh đỏ phía sau
        android.graphics.drawable.GradientDrawable glowBg = new android.graphics.drawable.GradientDrawable();
        glowBg.setGradientType(android.graphics.drawable.GradientDrawable.RADIAL_GRADIENT);
        glowBg.setColors(new int[]{ 0x4DC8173A, 0x00C8173A });
        glowBg.setGradientRadius(108 * d);
        splashGlow = new View(this);
        splashGlow.setBackground(glowBg);
        splashGlow.setAlpha(0f);
        ((android.widget.FrameLayout) splashGroup).addView(splashGlow, 0,
                new android.widget.FrameLayout.LayoutParams(Math.round(216 * d), Math.round(216 * d), android.view.Gravity.CENTER));

        // Khối đỏ bo góc (giống icon app), nền chuyển sắc như icon
        android.graphics.drawable.GradientDrawable disc = new android.graphics.drawable.GradientDrawable();
        disc.setGradientType(android.graphics.drawable.GradientDrawable.RADIAL_GRADIENT);
        disc.setColors(new int[]{ 0xFFC8173A, 0xFF9B0A24, 0xFF6A0617 });
        disc.setGradientCenter(0.3f, 0.28f);
        disc.setGradientRadius(side * 0.95f);
        disc.setCornerRadius(side * 0.225f);
        splashDisc.setBackground(disc);
        android.widget.FrameLayout.LayoutParams dp = new android.widget.FrameLayout.LayoutParams(side, side, android.view.Gravity.CENTER);
        splashDisc.setLayoutParams(dp);
        splashDisc.setAlpha(1f); splashDisc.setScaleX(1f); splashDisc.setScaleY(1f);

        // Chữ S vẽ nét, chồng đúng lên khối đỏ
        splashStroke = new SplashStrokeView(this);
        ((android.widget.FrameLayout) splashGroup).addView(splashStroke,
                new android.widget.FrameLayout.LayoutParams(side, side, android.view.Gravity.CENTER));

        // "My SAMHO" + dòng nhỏ "HR PORTAL"
        android.text.SpannableStringBuilder t = new android.text.SpannableStringBuilder("My SAMHO\nHR PORTAL");
        t.setSpan(new android.text.style.ForegroundColorSpan(0xFFDA3832), 0, 2, 0);
        t.setSpan(new android.text.style.ForegroundColorSpan(0xFF20293A), 3, 8, 0);
        t.setSpan(new android.text.style.StyleSpan(android.graphics.Typeface.BOLD), 0, 8, 0);
        t.setSpan(new android.text.style.RelativeSizeSpan(0.42f), 9, 18, 0);
        t.setSpan(new android.text.style.ForegroundColorSpan(0xFF94A3B8), 9, 18, 0);
        t.setSpan(new android.text.style.StyleSpan(android.graphics.Typeface.BOLD), 9, 18, 0);
        splashName.setText(t);
        splashName.setGravity(android.view.Gravity.CENTER);
        splashName.setTextSize(24);
        splashName.setLineSpacing(2 * d, 1f);

        // Nền cửa sổ (splash_window_bg) đã vẽ sẵn khối đỏ ở GIỮA màn hình trong lúc WebView khởi tạo. Trước
        // khung đầu tiên, dời cụm logo + tên (bằng padding) cho khối đỏ trùng đúng tâm đó → nối tiếp không nhảy.
        final View splashRoot = layoutSplash;
        splashRoot.getViewTreeObserver().addOnPreDrawListener(new android.view.ViewTreeObserver.OnPreDrawListener() {
            @Override public boolean onPreDraw() {
                splashRoot.getViewTreeObserver().removeOnPreDrawListener(this);
                int[] loc = new int[2];
                splashDisc.getLocationInWindow(loc);
                float dy = getWindow().getDecorView().getHeight() / 2f - (loc[1] + splashDisc.getHeight() / 2f);
                if (Math.abs(dy) < 1f) return true;
                int p = Math.round(Math.abs(dy) * 2);
                splashRoot.setPadding(0, dy > 0 ? p : 0, 0, dy > 0 ? 0 : p);
                return false;   // bỏ khung này, vẽ lại sau khi đã dời
            }
        });

        // Chạy khi view đã gắn vào cửa sổ (đo từ lúc người dùng thật sự nhìn thấy — máy chậm khung đầu mất ~1s)
        final View root = layoutSplash;
        root.post(() -> startSplashStages(root, d));
    }

    private void startSplashStages(final View root, final float d) {
        // 1. Chữ S xoá rồi tự viết lại (0.1s → 0.72s) — 1 ValueAnimator duy nhất, không nhiều mốc rời
        android.animation.ValueAnimator draw = android.animation.ValueAnimator.ofFloat(0f, 1f);
        draw.setDuration(620);
        draw.setStartDelay(100);
        final android.view.animation.Interpolator easeIn = new android.view.animation.AccelerateInterpolator(1.4f);
        final android.view.animation.Interpolator easeInOut = new android.view.animation.PathInterpolator(0.65f, 0f, 0.35f, 1f);
        draw.addUpdateListener(a -> {
            float f = (float) a.getAnimatedValue();
            if (f < 0.35f) splashStroke.setRange(easeIn.getInterpolation(f / 0.35f), 1f);       // xoá theo chiều viết
            else           splashStroke.setRange(0f, easeInOut.getInterpolation((f - 0.35f) / 0.65f)); // viết lại
        });
        draw.start();

        // 2. Logo "thở" (0.55s) + ánh đỏ toả
        android.animation.ValueAnimator breathe = android.animation.ValueAnimator.ofFloat(0f, 1f);
        breathe.setDuration(900);
        breathe.setStartDelay(550);
        breathe.addUpdateListener(a -> {
            float f = (float) a.getAnimatedValue();
            float sc = f < 0.4f ? 1f + 0.06f * EASE_SOFT.getInterpolation(f / 0.4f)
                                : 1.06f - 0.06f * EASE_SOFT.getInterpolation((f - 0.4f) / 0.6f);
            splashDisc.setScaleX(sc); splashDisc.setScaleY(sc);
            splashStroke.setScaleX(sc); splashStroke.setScaleY(sc);
            float g = f < 0.4f ? f / 0.4f : 1f - (f - 0.4f) / 0.6f;
            splashGlow.setAlpha(g);
            float gs = 0.8f + 0.45f * f;
            splashGlow.setScaleX(gs); splashGlow.setScaleY(gs);
        });
        breathe.start();

        // 3. Tên trượt lên (0.75s)
        splashName.setTranslationY(10 * d);
        splashName.animate().alpha(1f).translationY(0f).setStartDelay(750).setDuration(500)
                .setInterpolator(EASE_SOFT).start();

        splashIntroEndsAt = System.currentTimeMillis() + 1500;
        splashAnimStarted = true;
    }

    private void dismissSplash() {
        if (layoutSplash != null && layoutSplash.getVisibility() != View.GONE) {
            // Trang tải xong trước khi hoạt ảnh chạy hết -> chờ nốt rồi mới tắt, đừng cắt ngang.
            // Hoạt ảnh chưa kịp bắt đầu (view chưa gắn vào cửa sổ) -> chờ, đừng tắt khi người
            // dùng còn chưa thấy gì.
            if (!splashAnimStarted) { layoutSplash.postDelayed(this::dismissSplash, 120); return; }
            long remain = splashIntroEndsAt - System.currentTimeMillis();
            if (remain > 0) {
                layoutSplash.postDelayed(this::dismissSplash, remain);
                return;
            }
            // Thoát: icon phóng nhẹ + mờ, màn trắng mờ đi, TRANG APP hiện ra từ phía sau (mờ dần + 97%→100%)
            // — đúng với mọi trang đích (Đăng nhập hay Trang chủ).
            if (splashGroup != null) {
                splashGroup.animate().scaleX(1.35f).scaleY(1.35f).alpha(0f).setDuration(450)
                        .setInterpolator(EASE_SOFT).start();
            }
            if (splashName != null) splashName.animate().alpha(0f).setStartDelay(0).setDuration(250).start();
            if (webView != null) {
                webView.setScaleX(0.97f); webView.setScaleY(0.97f);
                webView.animate().scaleX(1f).scaleY(1f).setStartDelay(50).setDuration(500)
                        .setInterpolator(EASE_SOFT).start();
            }
            layoutSplash.animate().alpha(0f).setDuration(450).setInterpolator(EASE_SOFT).withEndAction(() ->
                layoutSplash.setVisibility(View.GONE)
            ).start();
        }
    }

    private boolean isNetworkAvailable() {
        ConnectivityManager connectivityManager = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        if (connectivityManager != null) {
            NetworkInfo activeNetworkInfo = connectivityManager.getActiveNetworkInfo();
            return activeNetworkInfo != null && activeNetworkInfo.isConnected();
        }
        return false;
    }

    private void requestNotificationPermission() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS)
                    != PackageManager.PERMISSION_GRANTED) {
                ActivityCompat.requestPermissions(this,
                    new String[]{Manifest.permission.POST_NOTIFICATIONS},
                    NOTIFICATION_PERMISSION_REQUEST_CODE);
            }
        }
    }

    private boolean checkCameraPermission() {
        return ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED;
    }

    private void requestCameraPermission() {
        ActivityCompat.requestPermissions(this, new String[]{Manifest.permission.CAMERA}, CAMERA_PERMISSION_REQUEST_CODE);
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == NOTIFICATION_PERMISSION_REQUEST_CODE) {
            // Không cần xử lý gì thêm — FCM tự hoạt động nếu permission được cấp
            return;
        }
        if (requestCode == CAMERA_PERMISSION_REQUEST_CODE) {
            if (grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED) {
                showCameraOptionDialog();
            } else {
                Toast.makeText(this, "Quyền Camera bị từ chối", Toast.LENGTH_SHORT).show();
                cancelFileChooser();
            }
            return;
        }
        if (requestCode == AUDIO_PERMISSION_REQUEST_CODE) {
            // Dù grant hay deny đều cho phép quay (deny → video sẽ không có tiếng)
            if (pendingVideoCaptureAfterPermission) {
                pendingVideoCaptureAfterPermission = false;
                launchCameraVideo();
            }
        }
    }

    private void cancelFileChooser() {
        if (mFilePathCallback != null) {
            mFilePathCallback.onReceiveValue(null);
            mFilePathCallback = null;
        }
        mPendingChooserParams = null;
    }

    // Check accept MIME types có chứa prefix nào không (ví dụ "image/" hay "video/")
    private boolean mimeTypesAccept(WebChromeClient.FileChooserParams params, String prefix) {
        String[] types = params.getAcceptTypes();
        if (types == null) return false;
        for (String t : types) {
            if (t == null) continue;
            t = t.trim().toLowerCase();
            if (t.startsWith(prefix)) return true;
            if (t.equals("*/*")) return true;
        }
        return false;
    }

    // Hỏi user: chụp ảnh / quay phim / chọn từ thư viện
    private void showMediaSourceDialog(boolean acceptsImage, boolean acceptsVideo) {
        java.util.List<String> labels  = new java.util.ArrayList<>();
        java.util.List<Integer> actions = new java.util.ArrayList<>(); // 0=photo, 1=video, 2=gallery
        if (acceptsImage) { labels.add("📷 Chụp ảnh");        actions.add(0); }
        if (acceptsVideo) { labels.add("🎥 Quay phim");       actions.add(1); }
        labels.add("🖼️ Chọn từ thư viện / File"); actions.add(2);

        new AlertDialog.Builder(this)
                .setTitle("Chọn nguồn")
                .setItems(labels.toArray(new String[0]), (dialog, which) -> {
                    int action = actions.get(which);
                    if (action == 0) {
                        if (checkCameraPermission()) launchCameraPhoto();
                        else requestCameraPermission();
                    } else if (action == 1) {
                        if (!checkCameraPermission()) { requestCameraPermission(); return; }
                        if (checkAudioPermission()) launchCameraVideo();
                        else {
                            pendingVideoCaptureAfterPermission = true;
                            ActivityCompat.requestPermissions(this,
                                    new String[]{Manifest.permission.RECORD_AUDIO},
                                    AUDIO_PERMISSION_REQUEST_CODE);
                        }
                    } else {
                        // Chọn từ thư viện — dùng intent từ chooserParams
                        if (mPendingChooserParams != null) {
                            try {
                                startActivityForResult(mPendingChooserParams.createIntent(), FILE_CHOOSER_RESULT_CODE);
                            } catch (Exception e) { cancelFileChooser(); }
                        } else { cancelFileChooser(); }
                    }
                })
                .setOnCancelListener(d -> cancelFileChooser())
                .show();
    }

    private boolean checkAudioPermission() {
        return ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED;
    }

    private void showCameraOptionDialog() {
        String[] options = { "📷 Chụp ảnh", "🎥 Quay phim" };
        new AlertDialog.Builder(this)
                .setTitle("Dùng camera để...")
                .setItems(options, (dialog, which) -> {
                    if (which == 0) {
                        launchCameraPhoto();
                    } else {
                        if (checkAudioPermission()) {
                            launchCameraVideo();
                        } else {
                            pendingVideoCaptureAfterPermission = true;
                            ActivityCompat.requestPermissions(this,
                                    new String[]{Manifest.permission.RECORD_AUDIO},
                                    AUDIO_PERMISSION_REQUEST_CODE);
                        }
                    }
                })
                .setOnCancelListener(d -> cancelFileChooser())
                .show();
    }

    private void launchCameraPhoto() {
        Intent takePictureIntent = new Intent(MediaStore.ACTION_IMAGE_CAPTURE);
        if (takePictureIntent.resolveActivity(getPackageManager()) == null) {
            Toast.makeText(this, "Không có app camera", Toast.LENGTH_SHORT).show();
            cancelFileChooser();
            return;
        }
        File photoFile = null;
        try {
            photoFile = File.createTempFile("camera_image_", ".jpg", getExternalCacheDir());
        } catch (IOException ignored) { }

        if (photoFile != null) {
            mCameraPhotoUri = FileProvider.getUriForFile(this,
                    getApplicationContext().getPackageName() + ".fileprovider",
                    photoFile);
            takePictureIntent.putExtra(MediaStore.EXTRA_OUTPUT, mCameraPhotoUri);
            takePictureIntent.addFlags(Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            // Chỉ cấp quyền GHI cho app Camera là chưa đủ — sau khi chụp xong, chính WebView (chạy ở
            // process sandbox riêng) phải ĐỌC LẠI file này để upload (vd form chữ ký ở ProfileUser)
            // nhưng không có quyền đọc content:// URI của FileProvider → đọc ra file rỗng/lỗi, upload
            // thất bại âm thầm, NV bị đá về lại trang chữ ký liên tục không ký được (điều tra
            // 2026-10-05 "NV mới load liên tục trang profile tới khi ký xong mới hết"). Cấp thêm
            // quyền đọc tường minh cho chính app mình để WebView đọc lại được bình thường.
            grantUriPermission(getPackageName(), mCameraPhotoUri,
                    Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            mCameraCaptureIsPhoto = true;
            // try: máy chặn/thiếu app camera ở lúc này vẫn có thể ném lỗi dù kiểm tra trước đó qua — huỷ chọn file thay vì crash
            try {
                startActivityForResult(takePictureIntent, FILE_CHOOSER_RESULT_CODE);
            } catch (Exception e) {
                cancelFileChooser();
                Toast.makeText(this, "Không mở được camera", Toast.LENGTH_SHORT).show();
            }
        } else {
            cancelFileChooser();
        }
    }

    // Nhiều máy Samsung bật sẵn "Ảnh hiệu suất cao (HEIF)" trong Cài đặt Camera -> ACTION_IMAGE_CAPTURE
    // vẫn ghi file HEIC thật vào đúng Uri .jpg mình chỉ định qua EXTRA_OUTPUT (máy phớt lờ đuôi file),
    // server (ImageSharp) không đọc được HEIC -> lỗi "Image cannot be loaded" khi NV cập nhật chữ ký
    // (xác nhận thật 2026-11-02). Android OS tự giải mã được cả JPEG lẫn HEIC qua BitmapFactory (dùng
    // chung codec hệ thống với app Camera), nên decode lại rồi ép ghi đè thành JPEG thật trước khi đưa
    // cho WebView upload — đảm bảo server luôn nhận đúng JPEG bất kể máy chụp ra định dạng gì.
    private void reencodeCameraPhotoToJpeg(Uri photoUri) {
        try {
            int orientation = ExifInterface.ORIENTATION_NORMAL;
            try (InputStream exifStream = getContentResolver().openInputStream(photoUri)) {
                if (exifStream != null) {
                    orientation = new ExifInterface(exifStream).getAttributeInt(
                            ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL);
                }
            } catch (Exception ignored) { }

            Bitmap bitmap;
            try (InputStream in = getContentResolver().openInputStream(photoUri)) {
                if (in == null) return;
                bitmap = BitmapFactory.decodeStream(in);
            }
            if (bitmap == null) return; // không decode được thì thôi, giữ nguyên file gốc như cũ

            Matrix matrix = new Matrix();
            switch (orientation) {
                case ExifInterface.ORIENTATION_ROTATE_90:  matrix.postRotate(90);  break;
                case ExifInterface.ORIENTATION_ROTATE_180: matrix.postRotate(180); break;
                case ExifInterface.ORIENTATION_ROTATE_270: matrix.postRotate(270); break;
                default: break; // NORMAL hoặc flip hiếm gặp từ camera thật — bỏ qua
            }
            if (!matrix.isIdentity()) {
                Bitmap rotated = Bitmap.createBitmap(bitmap, 0, 0, bitmap.getWidth(), bitmap.getHeight(), matrix, true);
                if (rotated != bitmap) bitmap.recycle();
                bitmap = rotated;
            }

            try (OutputStream out = getContentResolver().openOutputStream(photoUri, "wt")) {
                if (out != null) bitmap.compress(Bitmap.CompressFormat.JPEG, 92, out);
            }
            bitmap.recycle();
        } catch (Exception ignored) {
            // Lỗi re-encode (hiếm) -> giữ nguyên file gốc, để server tự báo lỗi như cũ thay vì crash app
        }
    }

    private void launchCameraVideo() {
        Intent takeVideoIntent = new Intent(MediaStore.ACTION_VIDEO_CAPTURE);
        if (takeVideoIntent.resolveActivity(getPackageManager()) == null) {
            Toast.makeText(this, "Không có app quay phim", Toast.LENGTH_SHORT).show();
            cancelFileChooser();
            return;
        }
        File videoFile = null;
        try {
            videoFile = File.createTempFile("camera_video_", ".mp4", getExternalCacheDir());
        } catch (IOException ignored) { }

        if (videoFile != null) {
            mCameraPhotoUri = FileProvider.getUriForFile(this,
                    getApplicationContext().getPackageName() + ".fileprovider",
                    videoFile);
            takeVideoIntent.putExtra(MediaStore.EXTRA_OUTPUT, mCameraPhotoUri);
            takeVideoIntent.addFlags(Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            // Cùng lý do với launchCameraPhoto() — WebView cần quyền đọc lại file sau khi quay xong.
            grantUriPermission(getPackageName(), mCameraPhotoUri,
                    Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_GRANT_WRITE_URI_PERMISSION);
            takeVideoIntent.putExtra(MediaStore.EXTRA_VIDEO_QUALITY, 1);          // high
            takeVideoIntent.putExtra(MediaStore.EXTRA_DURATION_LIMIT, 60);        // max 60s
            takeVideoIntent.putExtra(MediaStore.EXTRA_SIZE_LIMIT, 50L * 1024 * 1024); // 50MB
            mCameraCaptureIsPhoto = false;
            try {
                startActivityForResult(takeVideoIntent, FILE_CHOOSER_RESULT_CODE);
            } catch (Exception e) {
                cancelFileChooser();
                Toast.makeText(this, "Không mở được camera", Toast.LENGTH_SHORT).show();
            }
        } else {
            cancelFileChooser();
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        activeInstance = this;
        if (webView != null) webView.onResume();
        // Quay lại app sau khi làm việc ở nơi khác (duyệt đơn trên web, sếp ký trên máy khác...)
        // -> số trên widget có thể đã cũ, làm mới luôn.
        MySamhoWidgetProvider.requestRefresh(this);
    }

    @Override
    protected void onPause() {
        super.onPause();
        if (activeInstance == this) activeInstance = null;
        if (webView != null) webView.onPause();
    }

    @Override
    protected void onSaveInstanceState(@androidx.annotation.NonNull Bundle outState) {
        super.onSaveInstanceState(outState);
        if (webView != null) webView.saveState(outState);
        if (selectedBaseUrl != null) outState.putString("selected_base_url", selectedBaseUrl);
    }

    @Override
    protected void onRestoreInstanceState(@androidx.annotation.NonNull Bundle savedInstanceState) {
        super.onRestoreInstanceState(savedInstanceState);
        if (webView == null) return;
        // MIUI tắt app chạy nền lúc trang chưa tải xong -> trạng thái lưu RỖNG, restoreState không tải gì ->
        // màn chào đứng mãi (lỗi 07/12/2026). Không có trang để khôi phục thì khởi động lại như mở app mới.
        android.webkit.WebBackForwardList restored = webView.restoreState(savedInstanceState);
        if (restored == null || restored.getSize() == 0 || webView.getUrl() == null) {
            if (isNetworkAvailable()) autoSelectNetworkAndStart(false);
            else showNoInternetLayout();
        } else {
            armSplashWatchdog();
            if (!versionChecked) { versionChecked = true; checkAppVersion(); }
        }
    }

    @Override
    protected void onDestroy() {
        if (activeInstance == this) activeInstance = null;
        if (networkCallback != null) {
            try {
                ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
                if (cm != null) cm.unregisterNetworkCallback(networkCallback);
            } catch (Exception ignored) { }
            networkCallback = null;
        }
        if (webView != null) {
            webView.stopLoading();
            webView.setWebViewClient(null);
            webView.setWebChromeClient(null);
            webView.destroy();
            webView = null;
        }
        super.onDestroy();
    }

    // Instance đang foreground (nullable) — MySamhoFirebaseService.onMessageReceived() chỉ chạy khi
    // app đang mở, dùng để gọi ngược vào WebView báo web tự refresh badge (yêu cầu 2026-10-26: badge
    // không tự cập nhật real-time, phải F5 mới thấy số mới).
    private static MainActivity activeInstance;

    static void notifyForegroundPush() {
        if (activeInstance != null) activeInstance.callWeb("onNativeNotificationReceived", "");
    }

    private Bitmap loadScaledBitmap(int resId, int maxWidth, int maxHeight) {
        try {
            BitmapFactory.Options options = new BitmapFactory.Options();
            options.inJustDecodeBounds = true;
            BitmapFactory.decodeResource(getResources(), resId, options);
            options.inSampleSize = calculateInSampleSize(options, maxWidth, maxHeight);
            options.inJustDecodeBounds = false;
            return BitmapFactory.decodeResource(getResources(), resId, options);
        } catch (Exception e) {
            return null;
        }
    }

    private int calculateInSampleSize(BitmapFactory.Options options, int reqWidth, int reqHeight) {
        int inSampleSize = 1;
        if (options.outHeight > reqHeight || options.outWidth > reqWidth) {
            final int halfHeight = options.outHeight / 2;
            final int halfWidth = options.outWidth / 2;
            while ((halfHeight / inSampleSize) >= reqHeight && (halfWidth / inSampleSize) >= reqWidth) {
                inSampleSize *= 2;
            }
        }
        return inSampleSize;
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, @Nullable Intent data) {
        if (requestCode == FILE_CHOOSER_RESULT_CODE) {
            if (mFilePathCallback == null) {
                super.onActivityResult(requestCode, resultCode, data);
                return;
            }

            Uri[] results = null;

            if (resultCode == RESULT_OK) {
                if (data == null || data.getData() == null) {
                    if (mCameraPhotoUri != null) {
                        if (mCameraCaptureIsPhoto) reencodeCameraPhotoToJpeg(mCameraPhotoUri);
                        results = new Uri[]{mCameraPhotoUri};
                    }
                } else {
                    String dataString = data.getDataString();
                    if (dataString != null) {
                        results = new Uri[]{Uri.parse(dataString)};
                    }
                }
            }

            mFilePathCallback.onReceiveValue(results);
            mFilePathCallback = null;
            mPendingChooserParams = null;
        } else {
            super.onActivityResult(requestCode, resultCode, data);
        }
    }

    private void createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            NotificationChannel ch = new NotificationChannel(
                "mysamho_noti", "Thông báo My Samho", NotificationManager.IMPORTANCE_HIGH);
            ch.enableVibration(true);
            NotificationManager mgr = getSystemService(NotificationManager.class);
            mgr.createNotificationChannel(ch);
        }
    }

    // ───────────────────────────────────────────────────────────────
    // App version check — bắt cập nhật nếu version hiện tại < min trên server
    // ───────────────────────────────────────────────────────────────
    private void checkAppVersion() {
        new Thread(() -> {
            try {
                String currentVersion;
                try {
                    currentVersion = getPackageManager()
                            .getPackageInfo(getPackageName(), 0).versionName;
                } catch (PackageManager.NameNotFoundException e) { currentVersion = "0.0"; }

                // Bảo mật 2026-11-21: hỏi qua HR_web (/AppVersion/Check), KHÔNG gọi thẳng HR_api nữa. Trước đây
                // gọi HR_api kèm API key gắn cứng trong APK — ai giải nén APK là có key gọi được toàn bộ HR_api.
                // HR_web tự dùng key nằm trên server, app không cần biết key nào.
                String urlStr  = selectedBaseUrl + "/AppVersion/Check?platform=android&version="
                        + android.net.Uri.encode(currentVersion);

                HttpURLConnection conn = (HttpURLConnection) new URL(urlStr).openConnection();
                conn.setRequestMethod("GET");
                // Gọi thẳng bằng HttpURLConnection (không qua WebView) nên KHÔNG tự mang UA đã sửa ở
                // onCreate() — vẫn là UA mặc định Java/Dalvik, nghi bị chặn/treo bởi cùng WAF rule đã
                // phát hiện 2026-10-30 (bên iOS log thật AppVersion/check timeout -1001 lúc khởi động).
                // Gắn UA dạng trình duyệt + hậu tố riêng, đồng bộ WebView. Tăng timeout 5s->10s vì
                // request này chạy ngay lúc app khởi động, máy còn đang tải nặng các tiến trình khác.
                conn.setRequestProperty("User-Agent",
                        "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36 MySamhoMobile/Android");
                conn.setConnectTimeout(10000);
                conn.setReadTimeout(10000);

                StringBuilder sb = new StringBuilder();
                try (BufferedReader br = new BufferedReader(new InputStreamReader(conn.getInputStream()))) {
                    String line; while ((line = br.readLine()) != null) sb.append(line);
                }

                JSONObject json = new JSONObject(sb.toString());
                if (!json.optBoolean("success", false)) return;
                if (!json.optBoolean("forceUpdate", false)) return;

                String latest = json.optString("latestVersion", "?");
                String note   = json.optString("releaseNote", "Vui lòng cập nhật để tiếp tục sử dụng.");
                String update = json.optString("updateUrl", "");

                runOnUiThread(() -> showForceUpdateDialog(latest, note, update));
            } catch (Exception ignored) {
                // Không có mạng / API down → bỏ qua, không chặn user
            }
        }).start();
    }

    private void showForceUpdateDialog(String latestVersion, String note, String updateUrl) {
        if (isFinishing() || isDestroyed()) return;   // màn hình đã đóng mà vẫn show → BadTokenException (crash)
        new AlertDialog.Builder(this)
            .setTitle("Có bản cập nhật mới (v" + latestVersion + ")")
            .setMessage(note)
            .setCancelable(false)
            .setPositiveButton("Cập nhật ngay", (d, w) -> {
                try {
                    startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(updateUrl)));
                } catch (Exception ignored) {}
                finish();   // bắt buộc thoát app, không cho dùng tiếp
            })
            .setNegativeButton("Thoát", (d, w) -> finish())
            .show();
    }

    // Quét mã vạch tem máy (TPM) bằng Google Code Scanner (ML Kit): nhanh, tự lấy nét/zoom, không cần
    // trang web mở camera (không phụ thuộc HTTPS). Kết quả trả về trang web qua
    // window.onNativeBarcode(code) / onNativeBarcodeCancel() / onNativeBarcodeError(msg).
    // Máy không có Google Play Services -> onNativeBarcodeError -> trang web tự rơi về quét trong trang.
    void startNativeBarcodeScan() {
        // CODE_128 (tem máy TPM) + QR_CODE (tra cứu NV qua thẻ QR, Directory/Index — yêu cầu 2026-10-24:
        // đồng bộ với iOS, dùng chung 1 màn quét native cho mọi nơi gọi window.Android.scanBarcode()).
        try {
            GmsBarcodeScannerOptions options = new GmsBarcodeScannerOptions.Builder()
                    .setBarcodeFormats(Barcode.FORMAT_CODE_128, Barcode.FORMAT_QR_CODE)
                    .enableAutoZoom()
                    .build();
            GmsBarcodeScanner scanner = GmsBarcodeScanning.getClient(this, options);
            scanner.startScan()
                    .addOnSuccessListener(barcode -> callWeb("onNativeBarcode", barcode.getRawValue()))
                    .addOnCanceledListener(() -> callWeb("onNativeBarcodeCancel", ""))
                    .addOnFailureListener(e -> callWeb("onNativeBarcodeError", e.getMessage()));
        } catch (Exception e) {
            // Máy không có / Google Play Services lỗi, outdated — getClient()/startScan() có thể ném lỗi
            // NGAY LẬP TỨC (đồng bộ), không đi qua addOnFailureListener ở trên (bug thật 2026-11-10: app
            // crash/out ngay khi bấm quét, trước khi camera kịp mở). Bắt ở đây để rơi về đúng y như lỗi
            // async — web tự fallback sang quét trong trang (html5-qrcode), không crash cả app.
            callWeb("onNativeBarcodeError", e.getMessage());
        }
    }

    private void callWeb(String fn, String arg) {
        if (webView == null || isFinishing() || isDestroyed()) return;
        String js = "if(window." + fn + ")window." + fn + "(" + org.json.JSONObject.quote(arg == null ? "" : arg) + ");";
        webView.evaluateJavascript(js, null);
    }

    // Báo cho web TRẠNG THÁI THẬT của đăng nhập sinh trắc học trên máy này. Trước đây web mù tịt:
    // trang Cài đặt chỉ đọc lựa chọn trong localStorage nên luôn ghi "Đang bật" kể cả khi máy chưa lưu
    // mật khẩu nào -> NV bật xong, đăng xuất, không thấy vân tay và không hiểu vì sao (lỗi 2026-11-13).
    // Xem ghi chú ở bioLog() bên iOS — chỉ in ở bản Debug.
    // Không dùng BuildConfig.DEBUG vì AGP 8 mặc định không sinh lớp BuildConfig; đọc cờ debuggable
    // của chính app là đủ và không phải bật thêm tính năng build nào.
    // Kéo xuống để tải lại — giống UIRefreshControl bên iOS (2026-11-21). Chỉ kéo được khi trang đang ở đầu
    // VÀ web báo ngón tay không nằm trong 1 khung cuộn riêng/modal (NativeUi.pullAllowed, xem native-ui.js).
    private void setupPullToRefresh() {
        swipeRefresh = findViewById(R.id.swipeRefresh);
        if (swipeRefresh == null) return;
        swipeRefresh.setColorSchemeColors(0xFF6366F1, 0xFF8B5CF6);
        swipeRefresh.setOnChildScrollUpCallback((parent, child) ->
                webView == null || webView.getScrollY() > 0 || (nativeUi != null && !nativeUi.pullAllowed));
        swipeRefresh.setOnRefreshListener(() -> {
            if (webView == null || webView.getUrl() == null || !webView.getUrl().startsWith("http")) {
                swipeRefresh.setRefreshing(false);
                checkNetworkAndLoadUrl();
            } else {
                webView.reload();
            }
        });
    }

    private boolean isAppDebuggable() {
        return (getApplicationInfo().flags & android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE) != 0;
    }

    // Bảo mật 2026-11-21: chỉ trang của chính HR_Web được mở TRONG app. Cầu nối window.Android (lấy token
    // FCM, nhận mật khẩu để lưu đăng nhập vân tay...) gắn vào MỌI trang WebView mở ra — trước đây bấm 1
    // link ngoài trong bản tin/thông báo là trang lạ cũng chạy trong app và gọi được cầu nối đó.
    // Link http(s) sang tên miền khác -> mở bằng trình duyệt của máy; tel:/mailto:/... -> app tương ứng.
    private static final java.util.Set<String> APP_HOSTS = new java.util.HashSet<>(java.util.Arrays.asList(
            hostOf(INTERNAL_BASE_URL), hostOf(EXTERNAL_BASE_URL), "192.168.1.24"));

    private static String hostOf(String url) {
        try { String h = Uri.parse(url).getHost(); return h == null ? "" : h.toLowerCase(java.util.Locale.ROOT); }
        catch (Exception e) { return ""; }
    }

    /** true = app tự xử lý (không cho WebView mở). */
    private boolean openOutsideIfForeign(Uri uri) {
        if (uri == null) return false;
        String scheme = uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(java.util.Locale.ROOT);
        if (scheme.equals("about") || scheme.equals("blob") || scheme.equals("data") || scheme.equals("javascript"))
            return false;
        if ((scheme.equals("http") || scheme.equals("https"))
                && APP_HOSTS.contains(uri.getHost() == null ? "" : uri.getHost().toLowerCase(java.util.Locale.ROOT)))
            return false;
        try { startActivity(new Intent(Intent.ACTION_VIEW, uri)); } catch (Exception ignored) { }
        return true;
    }

    private static void bioLog(Context ctx, String msg) {
        if (ctx != null && (ctx.getApplicationInfo().flags & android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE) != 0)
            android.util.Log.d("BIO", msg);
    }

    private void injectBioState() {
        if (webView == null) return;
        int allowed = BiometricManager.Authenticators.BIOMETRIC_STRONG
                | BiometricManager.Authenticators.BIOMETRIC_WEAK;
        boolean canBio = BiometricManager.from(this).canAuthenticate(allowed) == BiometricManager.BIOMETRIC_SUCCESS;
        boolean hasCreds = BiometricCredentialHelper.hasStoredCredentials(this);
        String js = "window.__bioState={supported:true,canBiometric:" + canBio + ",hasCreds:" + hasCreds + "};"
                + "window.dispatchEvent(new Event('biostate'));";
        webView.evaluateJavascript(js, null);
    }

    // Đăng nhập vân tay/Face Unlock — tự xác nhận/huỷ pendingCredentials dựa vào trang vừa tải xong
    // có còn là Login không, và tự kích hoạt sinh trắc học khi vừa landing lại trang Login (session
    // hết hạn) mà đã có credentials lưu sẵn.
    private void handleBiometricLoginState(boolean isLoginPage) {

        // BUG 2026-11-13: hasTriedBiometricLogin chỉ bật 1 lần rồi KHÔNG BAO GIỜ tắt -> NV bấm Đăng xuất
        // rồi quay lại Login trong cùng lần mở app thì vân tay không hiện nữa, phải tắt hẳn app mới hỏi
        // lại. Rời khỏi Login (đã đăng nhập xong) thì cho phép hỏi lại ở lần quay về Login kế tiếp.
        if (!isLoginPage) hasTriedBiometricLogin = false;
        bioLog(this, "onPageFinished isLogin=" + isLoginPage + " pending=" + (pendingCredEmpcd != null)
                + " tried=" + hasTriedBiometricLogin + " hasCreds=" + BiometricCredentialHelper.hasStoredCredentials(this));

        if (pendingCredEmpcd != null) {
            String empcd = pendingCredEmpcd, password = pendingCredPassword;
            pendingCredEmpcd = null;
            pendingCredPassword = null;
            if (!isLoginPage) {
                // Vừa submit xong, điều hướng sang trang khác Login -> đăng nhập đúng -> lưu thật.
                BiometricCredentialHelper.save(this, empcd, password);
                bioLog(this, "da luu, doc lai hasCreds=" + BiometricCredentialHelper.hasStoredCredentials(this));
            }
            // Vẫn còn ở Login -> đăng nhập sai -> KHÔNG lưu (tránh lưu nhầm mật khẩu sai).
            return;
        }

        if (!isLoginPage || hasTriedBiometricLogin || !BiometricCredentialHelper.hasStoredCredentials(this)) return;
        // Trước chỉ nhận BIOMETRIC_STRONG: rất nhiều máy Android xếp mở khoá KHUÔN MẶT là WEAK, nên máy
        // chỉ có face unlock thì hàm này trả về khác SUCCESS -> thoát im lặng, NV bật xong chờ hoài
        // không thấy gì. Nhận thêm WEAK để các máy đó dùng được (vân tay vẫn là STRONG như cũ).
        final int allowed = BiometricManager.Authenticators.BIOMETRIC_STRONG
                | BiometricManager.Authenticators.BIOMETRIC_WEAK;
        int can = BiometricManager.from(this).canAuthenticate(allowed);
        bioLog(this, "canAuthenticate(STRONG|WEAK)=" + can + " (0=OK, 1=tam thoi loi, 11=chua dang ky, 12=khong co phan cung)");
        if (can != BiometricManager.BIOMETRIC_SUCCESS) return;
        hasTriedBiometricLogin = true;
        bioLog(this, "dang bat sinh trac hoc...");

        BiometricPrompt.PromptInfo promptInfo = new BiometricPrompt.PromptInfo.Builder()
                .setTitle("Đăng nhập My Samho")
                .setNegativeButtonText("Huỷ")
                .setAllowedAuthenticators(allowed)
                .build();
        BiometricPrompt prompt = new BiometricPrompt(this, ContextCompat.getMainExecutor(this),
                new BiometricPrompt.AuthenticationCallback() {
                    @Override
                    public void onAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) {
                        String empcd = BiometricCredentialHelper.getEmpcd(MainActivity.this);
                        String password = BiometricCredentialHelper.getPassword(MainActivity.this);
                        if (empcd == null || password == null || webView == null) return;
                        String js = "(function(){"
                                + "var e=document.getElementById('EMPCD'), p=document.getElementById('passwordInput');"
                                + "var f=document.querySelector('.login-body form');"
                                + "if(e&&p&&f){ e.value=" + org.json.JSONObject.quote(empcd)
                                + "; p.value=" + org.json.JSONObject.quote(password) + "; f.submit(); }"
                                + "})();";
                        webView.evaluateJavascript(js, null);
                    }
                });
        prompt.authenticate(promptInfo);
    }

    // JavaScript interface — web app gọi Android.getFcmToken() / clearNotifications()
    public static class WebAppInterface {
        private final Context mContext;
        WebAppInterface(Context ctx) { mContext = ctx; }

        @android.webkit.JavascriptInterface
        public String getFcmToken() {
            return MySamhoFirebaseService.getSavedToken(mContext);
        }

        // Web gọi Android.scanBarcode() để mở màn hình quét mã vạch gốc (xem startNativeBarcodeScan).
        @android.webkit.JavascriptInterface
        public void scanBarcode() {
            if (mContext instanceof MainActivity) {
                MainActivity a = (MainActivity) mContext;
                a.runOnUiThread(a::startNativeBarcodeScan);
            }
        }

        // ── Thêm widget vào màn hình chính ngay từ trang Cài đặt ────────────────────────────
        // Lý do: phần lớn người dùng là công nhân, không ai biết phải nhấn giữ màn hình rồi mò trong
        // danh sách tiện ích. Android 8.0 trở lên có sẵn hộp thoại hệ thống làm việc này.
        //
        // canPinWidget() để web TỰ QUYẾT hiện hay ẩn nút: Android 7 không có hàm, và vài launcher
        // (kể cả một số launcher hãng) trả về không hỗ trợ. Thà ẩn nút còn hơn để nút bấm không ăn.
        @android.webkit.JavascriptInterface
        public boolean canPinWidget() {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return false;
            try {
                android.appwidget.AppWidgetManager m =
                        (android.appwidget.AppWidgetManager) mContext.getSystemService(Context.APPWIDGET_SERVICE);
                return m != null && m.isRequestPinAppWidgetSupported();
            } catch (Throwable t) {
                return false;
            }
        }

        /** Trả true nếu ĐÃ bật được hộp thoại. Người dùng bấm Huỷ trong hộp thoại thì Android
         *  không báo lại cho app biết — đó là giới hạn của hệ điều hành, không phải thiếu sót ở đây. */
        @android.webkit.JavascriptInterface
        public boolean pinWidget() {
            if (!canPinWidget()) return false;
            try {
                android.appwidget.AppWidgetManager m =
                        (android.appwidget.AppWidgetManager) mContext.getSystemService(Context.APPWIDGET_SERVICE);
                android.content.ComponentName cn =
                        new android.content.ComponentName(mContext, MySamhoWidgetProvider.class);
                return m.requestPinAppWidget(cn, null, null);
            } catch (Throwable t) {
                return false;
            }
        }

        // Thông báo / xác nhận / rung bằng giao diện GỐC — 1 bridge generic cho mọi trang (native-ui.js, NativeUi.java)
        @android.webkit.JavascriptInterface
        public void nativeUI(String json) {
            if (mContext instanceof MainActivity) {
                MainActivity a = (MainActivity) mContext;
                if (a.nativeUi != null) a.nativeUi.handle(json);
            }
        }

        // Gọi khi user logout — xoá hết noti FCM còn trong tray của thiết bị
        @android.webkit.JavascriptInterface
        public void clearAllNotifications() {
            NotificationManager mgr = (NotificationManager) mContext.getSystemService(Context.NOTIFICATION_SERVICE);
            if (mgr != null) mgr.cancelAll();
        }

        // Web gọi lúc submit form Login (Login.cshtml) — CHƯA lưu thật ngay, chỉ giữ tạm; MainActivity
        // tự xác nhận/huỷ ở onPageFinished (xem handleBiometricLoginState).
        @android.webkit.JavascriptInterface
        public void saveCredentials(String empcd, String password) {
            bioLog(mContext, "web goi saveCredentials");
            if (mContext instanceof MainActivity && empcd != null && !empcd.isEmpty()
                    && password != null && !password.isEmpty()) {
                MainActivity a = (MainActivity) mContext;
                a.runOnUiThread(() -> {
                    a.pendingCredEmpcd = empcd;
                    a.pendingCredPassword = password;
                });
            }
        }

        // Web gọi lúc đăng xuất chủ động (_Layout.cshtml logoutForm) — KHÔNG muốn tự đăng nhập lại nữa.
        @android.webkit.JavascriptInterface
        public void clearCredentials() {
            bioLog(mContext, "web goi clearCredentials  <-- xoa mat khau da luu");
            BiometricCredentialHelper.clear(mContext);
            // Đăng xuất -> xoá snapshot, không để số liệu của người cũ nằm lại trên màn hình chính
            // của máy (máy dùng chung giữa các ca là chuyện có thật ở xưởng).
            WidgetData.clear(mContext);
            AppShortcuts.clear(mContext);
            MySamhoWidgetProvider.requestRefresh(mContext);
            if (mContext instanceof MainActivity) {
                MainActivity a = (MainActivity) mContext;
                a.runOnUiThread(() -> { a.pendingCredEmpcd = null; a.pendingCredPassword = null; });
            }
        }
    }
}