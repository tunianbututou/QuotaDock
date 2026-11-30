using System.Globalization;
using System.Text.RegularExpressions;
using QuotaDock.Core;

namespace QuotaDock.Windows.UI;

public static partial class Localization
{
    public static IReadOnlyList<(string Id, string Name)> Languages { get; } = new (string, string)[]
    {
        ("simplified", "简体中文"), ("traditional", "繁體中文"), ("english", "English"),
        ("french", "le français"), ("korean", "한국어"), ("japanese", "日本語"),
        ("arabic", "العربية"), ("spanish", "español"), ("portuguese", "português")
    };
    private static int index;
    public static string Language => Languages[index].Id;
    public static bool IsRightToLeft => index == 6;
    public static bool IsCompactScript => index is 0 or 1 or 4 or 5;
    public static void Apply(string language) => index = Math.Max(0, Array.FindIndex(Languages.ToArray(), l => l.Id == language));
    public static string Text(string key) => Table.TryGetValue(key, out var values) ? values[index] : key;
    public static string Format(string key, params object[] args)
    {
        int next = 0;
        return Regex.Replace(Text(key), @"%%|%(?:\d+\$)?(?:\.\d+)?(?:ld|d|f|@)", m =>
        {
            if (m.Value == "%%") return "%";
            if (next >= args.Length) return m.Value;
            return Convert.ToString(args[next++], CultureInfo.CurrentCulture) ?? "";
        });
    }
    public static string QuotaLabel(int minutes) => minutes <= 0 ? Text("quotaPlain") : minutes >= 10080
        ? minutes >= 20160 ? Format("quotaWeeks", minutes / 10080) : Text("quotaWeekly")
        : minutes % 60 == 0 ? Format("quotaHours", minutes / 60) : Format("quotaMinutes", minutes);
    public static string RowLabel(int minutes) => minutes >= 10080 ? Text("rowWeekly") : minutes % 60 == 0 ? Format("rowHours", minutes / 60) : Format("rowMinutes", minutes);
    public static string ShortLabel(int minutes) => minutes >= 10080 ? Text("shortWeekly") : minutes % 60 == 0 ? Format("shortHours", minutes / 60) : Format("shortMinutes", minutes);
    private static readonly string[][] Units =
    [ ["天", "小时", "分钟", "秒", " "], ["天", "小時", "分鐘", "秒", " "], ["d", "h", "m", "s", ""],
      ["j", "h", "min", "s", " "], ["일", "시간", "분", "초", ""], ["日", "時間", "分", "秒", ""],
      ["ي", "س", "د", "ث", " "], ["d", "h", "min", "s", " "], ["d", "h", "min", "s", " "] ];
    private static string Unit(int value, int part) => $"{value}{Units[index][4]}{Units[index][part]}";
    public static string Countdown(TimeSpan time)
    {
        var total = Math.Max(0L, (long)Math.Round(time.TotalSeconds));
        if (total >= 93600) return Unit((int)(total / 86400), 0) + (total % 86400 >= 3600 ? " " + Unit((int)(total % 86400 / 3600), 1) : "");
        return total >= 3600 ? $"{total / 3600}:{total % 3600 / 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
    }
    public static string Interval(int seconds) => seconds >= 3600 ? Unit(seconds / 3600, 1) : seconds >= 60 ? Unit(seconds / 60, 2) : Unit(seconds, 3);
    public static string EstimateCaption(QuotaUsageEstimate? estimate, DateTimeOffset? resetAt = null)
    {
        if (estimate?.Forecast is { } forecast)
            return resetAt.HasValue && forecast.ZeroDate >= resetAt ? Text("estimateBeforeReset") : Format("estimateFalling", Countdown(forecast.ZeroDate - DateTimeOffset.Now));
        return Text(estimate?.State.ToString() switch { "Steady" => "estimateSteady", "Exhausted" => "estimateExhausted", _ => "estimateCollecting" });
    }
    public static string Extra(string key) => Extras.TryGetValue(key, out var values) ? values[index] : Text(key);
    private static readonly Dictionary<string, string[]> Extras = new()
    {
        ["modeExpanded"] = ["完整悬浮窗","完整懸浮窗","Full HUD","Panneau complet","전체 패널","フルパネル","النافذة الكاملة","Panel completo","Painel completo"],
        ["modePill"] = ["横向迷你条","橫向迷你條","Horizontal mini","Mini barre horizontale","가로 미니 막대","横向きミニバー","شريط أفقي مصغر","Barra horizontal","Barra horizontal"],
        ["modeRail"] = ["竖向侧边条","直向側邊條","Vertical side rail","Barre latérale verticale","세로 사이드바","縦向きサイドバー","شريط جانبي عمودي","Barra lateral vertical","Barra lateral vertical"],
        ["followDesktop"] = ["跟随当前虚拟桌面", "跟隨目前虛擬桌面", "Follow active virtual desktop", "Suivre le bureau actif", "현재 가상 데스크톱 따라가기", "現在の仮想デスクトップに追従", "اتباع سطح المكتب الحالي", "Seguir escritorio activo", "Seguir área de trabalho ativa"],
        ["followHint"] = ["每250ms检查。优先读取当前桌面标识，支持空桌面；系统不提供标识时回退普通窗口。", "每250ms檢查目前桌面標識，支援空桌面；不可用時回退一般視窗。", "Checks every 250ms. Uses the current desktop ID, including empty desktops; falls back to ordinary windows if unavailable.", "Vérifie toutes les 250ms. Identifie aussi les bureaux vides, avec repli sur les fenêtres si nécessaire.", "250ms마다 현재 데스크톱 ID를 확인합니다. 빈 데스크톱도 지원하며 필요하면 일반 창으로 대체합니다.", "250msごとに現在のデスクトップIDを確認。空のデスクトップにも対応し、利用できない場合は通常のウィンドウを使用します。", "يفحص معرّف سطح المكتب كل 250ms، بما في ذلك الأسطح الفارغة، ويستخدم النوافذ العادية عند تعذر ذلك.", "Comprueba el ID cada 250ms, incluidos escritorios vacíos; recurre a ventanas si no está disponible.", "Verifica o ID a cada 250ms, incluindo áreas vazias; usa janelas comuns se indisponível."],
        ["alerts"] = ["额度提醒", "額度提醒", "Quota alerts", "Alertes de quota", "할당량 알림", "クォータ通知", "تنبيهات الحصة", "Alertas de cuota", "Alertas de cota"],
        ["enableAlerts"] = ["启用低额度提醒", "啟用低額度提醒", "Enable low-quota alerts", "Alertes de quota faible", "할당량 부족 알림", "残量低下の通知", "تنبيهات انخفاض الحصة", "Avisar de cuota baja", "Alertar sobre cota baixa"],
        ["threshold"] = ["低于此剩余比例时提醒", "低於此剩餘比例時提醒", "Alert below remaining percentage", "Alerter sous ce pourcentage", "잔량이 이 비율 미만일 때 알림", "この残量を下回ったら通知", "التنبيه عندما تقل النسبة", "Avisar por debajo de este porcentaje", "Alertar abaixo desta porcentagem"],
        ["resetAlerts"] = ["额度重置时提醒", "額度重置時提醒", "Notify when quota resets", "Alerter lors des réinitialisations", "할당량 초기화 알림", "リセット時に通知", "التنبيه عند إعادة التعيين", "Avisar al restablecerse", "Alertar ao redefinir"],
        ["plotHelp"] = ["滚轮缩放 · 拖动平移 · 双击回到现在", "滾輪縮放 · 拖曳平移 · 按兩下回到現在", "Scroll to zoom · Drag to pan · Double-click for now", "Molette : zoom · Glisser : déplacer · Double-clic : présent", "휠로 확대 · 드래그로 이동 · 더블 클릭으로 현재", "ホイールでズーム · ドラッグで移動 · ダブルクリックで現在", "مرر للتكبير · اسحب للتحريك · انقر مرتين للآن", "Rueda: zoom · Arrastrar: mover · Doble clic: ahora", "Roda: zoom · Arrastar: mover · Clique duplo: agora"],
        ["now"] = ["现在", "現在", "Now", "Maintenant", "현재", "現在", "الآن", "Ahora", "Agora"],
        ["dataNote"] = ["历史仅保存在本机，保留 45 天。", "歷史僅儲存在本機，保留 45 天。", "History stays on this PC for 45 days.", "Historique local, conservé 45 jours.", "기록은 이 PC에 45일간 저장됩니다.", "履歴はこの PC に45日間保存されます。", "يُحفظ السجل محليًا لمدة 45 يومًا.", "El historial se guarda localmente 45 días.", "O histórico é local e mantido por 45 dias."],
        ["taskbarWindow"] = ["任务栏窗口模式", "工作列視窗模式", "Taskbar window mode", "Mode fenêtre dans la barre des tâches", "작업 표시줄 창 모드", "タスクバー表示モード", "وضع نافذة شريط المهام", "Modo de ventana en la barra de tareas", "Modo de janela na barra de tarefas"],
        ["desktopHint"] = ["启用任务栏窗口模式后，可通过 Windows 任务视图手动固定到所有桌面；自动固定未实现。", "啟用工作列視窗模式後，可透過 Windows 工作檢視手動固定到所有桌面；尚未實作自動固定。", "Enable taskbar window mode, then pin the widget to all desktops manually in Windows Task View. Automatic pinning is not implemented.", "Activez le mode fenêtre dans la barre des tâches, puis épinglez manuellement le widget sur tous les bureaux via la Vue des tâches Windows. L’épinglage automatique n’est pas disponible.", "작업 표시줄 창 모드를 켠 후 Windows 작업 보기에서 모든 데스크톱에 수동으로 고정할 수 있습니다. 자동 고정은 지원하지 않습니다.", "タスクバー表示モードを有効にすると、Windows タスクビューから全デスクトップに手動で固定できます。自動固定は未実装です。", "فعّل وضع نافذة شريط المهام، ثم ثبّت النافذة يدويًا على جميع الأسطح من عرض المهام في Windows. التثبيت التلقائي غير متاح.", "Activa el modo de ventana en la barra de tareas y fija el widget manualmente en todos los escritorios desde la Vista de tareas de Windows. La fijación automática no está implementada.", "Ative o modo de janela na barra de tarefas e fixe o widget manualmente em todas as áreas pela Visão de Tarefas do Windows. A fixação automática não foi implementada."],
        ["windowsCapture"] = ["允许悬浮窗被其他窗口覆盖", "允許懸浮窗被其他視窗覆蓋", "Allow other windows to cover the widget", "Autoriser les fenêtres à couvrir le widget", "다른 창이 위젯을 가릴 수 있음", "他のウィンドウを手前に表示", "السماح للنوافذ بتغطية النافذة العائمة", "Permitir que otras ventanas cubran el widget", "Permitir que outras janelas cubram o widget"],
    };
}
