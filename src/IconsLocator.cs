using System.Windows;
using System.Windows.Automation;

namespace TaskbarLyrics;

/// <summary>
/// Где на панели задач Windows 11 начинаются значки приложений (кнопка «Пуск» — первая в их ряду,
/// при выравнивании по центру она сдвигается, когда приложения открываются и закрываются).
/// Для режима «Прижать слева к значкам». Элемент находим через UI Automation один раз, дальше только
/// читаем его прямоугольник. Вызывать из фонового потока, не из двух сразу.
/// </summary>
internal static class IconsLocator
{
    static AutomationElement? _el;
    static DateTime _searched;

    /// <summary>Прямоугольник кнопки «Пуск» Windows 11, физ. пиксели; null — не нашли (или Windows 10).</summary>
    public static Native.RECT? FindStart()
    {
        // Windows 10: «Пуск» всегда у левого края — слева от значков места нет
        if (Native.WindowsBuild < 22000) return null;
        var taskbar = Native.TaskbarHandle();
        if (taskbar == IntPtr.Zero) return null;
        if (_el != null)
        {
            try { if (ToRect(_el.Current.BoundingRectangle) is { } r) return r; }
            catch { }
            _el = null; // элемент устарел (Проводник перестроил панель) — найдём заново
        }
        // Полный поиск по панели стоит десятки миллисекунд — не чаще раза в секунду
        if ((DateTime.Now - _searched).TotalSeconds < 1) return null;
        _searched = DateTime.Now;
        try
        {
            var el = AutomationElement.FromHandle(taskbar).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
            if (el != null && ToRect(el.Current.BoundingRectangle) is { } r)
            {
                _el = el;
                return r;
            }
        }
        catch { }
        return null;
    }

    static AutomationElement? _first;
    static DateTime _firstSearched;
    static bool _firstLogged;

    /// <summary>
    /// Прямоугольник самого левого значка приложения (закреплённого или открытого), физ. пиксели; null — не нашли.
    /// Для мода «Start button always on the left»: там «Пуск» у края, а ряд значков начинается с первого значка.
    /// Какой значок крайний, может поменяться (закрепили/открепили) — раз в 2 с ищем заново.
    /// </summary>
    public static Native.RECT? FindFirstIcon()
    {
        if (Native.WindowsBuild < 22000) return null;
        var taskbar = Native.TaskbarHandle();
        if (taskbar == IntPtr.Zero) return null;
        var since = (DateTime.Now - _firstSearched).TotalSeconds;
        if (_first != null && since < 2)
        {
            try { if (ToRect(_first.Current.BoundingRectangle) is { } r) return r; }
            catch { }
            _first = null;
        }
        if (_first == null && since < 1) return null;
        _firstSearched = DateTime.Now;
        try
        {
            // Кнопки приложений на панели Windows 11 — элементы класса Taskbar.TaskListButtonAutomationPeer
            var all = AutomationElement.FromHandle(taskbar).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "Taskbar.TaskListButtonAutomationPeer"));
            AutomationElement? best = null;
            Native.RECT? bestRect = null;
            foreach (AutomationElement el in all)
            {
                if (ToRect(el.Current.BoundingRectangle) is not { } r) continue;
                if (bestRect is not { } b || r.Left < b.Left) { best = el; bestRect = r; }
            }
            if (!_firstLogged)
            {
                _firstLogged = true;
                Diag.Write($"Icons: {all.Count} app buttons found, leftmost at {(bestRect is { } f ? f.Left.ToString() : "—")}");
            }
            _first = best;
            return bestRect;
        }
        catch (Exception ex) { Diag.Write("Icons: app buttons lookup failed — " + ex.Message); }
        return null;
    }

    static Native.RECT? ToRect(Rect r) =>
        r.IsEmpty || r.Width < 8 || r.Height < 8 ? null : new Native.RECT
        {
            Left = (int)Math.Round(r.Left), Top = (int)Math.Round(r.Top),
            Right = (int)Math.Round(r.Right), Bottom = (int)Math.Round(r.Bottom),
        };
}
