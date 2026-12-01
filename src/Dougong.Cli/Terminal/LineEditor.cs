using System.Text;

namespace Dougong.Cli.Terminal;

/// <summary>
/// 交互式行编辑器的纯逻辑内核（编辑、历史导航、Tab 补全、宽字符视口裁剪）。
/// 不触碰 <see cref="Console"/>，可在任何环境里完整做确定性测试。
/// </summary>
public sealed class LineEditBuffer
{
    private readonly List<string> _history = [];
    private readonly int _maxHistory;
    private readonly Func<string, IReadOnlyList<string>>? _completer;

    private string _text = string.Empty;
    private int _cursor;

    // 历史浏览状态：_historyIndex == -1 表示正在编辑新输入（草稿）。
    private int _historyIndex = -1;
    private string _draft = string.Empty;

    // 连续 Tab 循环补全状态。
    private IReadOnlyList<string>? _completionCandidates;
    private int _completionIndex = -1;

    /// <summary>构造编辑缓冲。</summary>
    /// <param name="completer">根据当前全文返回补全候选列表（完整替换文本）；null 表示不补全。</param>
    /// <param name="maxHistory">历史记录最大保留条数。</param>
    public LineEditBuffer(
        Func<string, IReadOnlyList<string>>? completer = null,
        int maxHistory = 200)
    {
        _completer = completer;
        _maxHistory = Math.Max(1, maxHistory);
    }

    /// <summary>当前缓冲区文本。</summary>
    public string Text => _text;

    /// <summary>当前光标位置（UTF-16 字符索引，范围 0..Text.Length）。</summary>
    public int Cursor => _cursor;

    /// <summary>已记录的历史条数。</summary>
    public int HistoryCount => _history.Count;

    /// <summary>清空当前行并复位历史与补全状态。</summary>
    public void Reset()
    {
        _text = string.Empty;
        _cursor = 0;
        _historyIndex = -1;
        _draft = string.Empty;
        ClearCompletion();
    }

    /// <summary>记入一条非空历史（连续重复不重复记）。</summary>
    public void AddHistory(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (_history.Count > 0 && string.Equals(_history[^1], line, StringComparison.Ordinal))
            return;

        _history.Add(line);
        if (_history.Count > _maxHistory)
            _history.RemoveAt(0);
    }

    /// <summary>在光标处插入字符或字符串。</summary>
    public void Insert(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        ClearCompletion();
        _text = _text.Insert(_cursor, value);
        _cursor += value.Length;
    }

    /// <summary>在光标处插入单个字符。</summary>
    public void Insert(char ch)
    {
        ClearCompletion();
        _text = _text.Insert(_cursor, ch.ToString());
        _cursor++;
    }

    /// <summary>向左移动一个 Unicode 标量（跳过代理对）。</summary>
    public void MoveLeft()
    {
        ClearCompletion();
        if (_cursor <= 0) return;
        _cursor--;
        if (_cursor > 0 && char.IsLowSurrogate(_text[_cursor]) && char.IsHighSurrogate(_text[_cursor - 1]))
            _cursor--;
    }

    /// <summary>向右移动一个 Unicode 标量（跳过代理对）。</summary>
    public void MoveRight()
    {
        ClearCompletion();
        if (_cursor >= _text.Length) return;
        if (char.IsHighSurrogate(_text[_cursor]) && _cursor + 1 < _text.Length && char.IsLowSurrogate(_text[_cursor + 1]))
            _cursor += 2;
        else
            _cursor++;
    }

    /// <summary>移到行首（Home / Ctrl+A）。</summary>
    public void MoveHome()
    {
        ClearCompletion();
        _cursor = 0;
    }

    /// <summary>移到行尾（End / Ctrl+E）。</summary>
    public void MoveEnd()
    {
        ClearCompletion();
        _cursor = _text.Length;
    }

    /// <summary>退格删除光标前一个字符（兼容代理对）。</summary>
    public void Backspace()
    {
        ClearCompletion();
        if (_cursor <= 0) return;
        var prev = _cursor - 1;
        if (prev > 0 && char.IsLowSurrogate(_text[prev]) && char.IsHighSurrogate(_text[prev - 1]))
            prev--;

        _text = _text.Remove(prev, _cursor - prev);
        _cursor = prev;
    }

    /// <summary>删除光标后一个字符（Delete，兼容代理对）。</summary>
    public void Delete()
    {
        ClearCompletion();
        if (_cursor >= _text.Length) return;
        var len = char.IsHighSurrogate(_text[_cursor])
            && _cursor + 1 < _text.Length
            && char.IsLowSurrogate(_text[_cursor + 1])
                ? 2
                : 1;
        _text = _text.Remove(_cursor, len);
    }

    /// <summary>删除光标前到行首的内容（Ctrl+U）。</summary>
    public void KillToStart()
    {
        ClearCompletion();
        if (_cursor <= 0) return;
        _text = _text[_cursor..];
        _cursor = 0;
    }

    /// <summary>删除光标后到行尾的内容（Ctrl+K）。</summary>
    public void KillToEnd()
    {
        ClearCompletion();
        if (_cursor >= _text.Length) return;
        _text = _text[.._cursor];
    }

    /// <summary>删除光标前一个词（Ctrl+W）。</summary>
    public void KillPreviousWord()
    {
        ClearCompletion();
        if (_cursor <= 0) return;
        var start = _cursor;
        while (start > 0 && char.IsWhiteSpace(_text[start - 1])) start--;
        while (start > 0 && !char.IsWhiteSpace(_text[start - 1])) start--;
        _text = _text.Remove(start, _cursor - start);
        _cursor = start;
    }

    /// <summary>向上翻历史（UpArrow）。</summary>
    public bool HistoryPrevious()
    {
        ClearCompletion();
        if (_history.Count == 0) return false;

        if (_historyIndex == -1)
        {
            _draft = _text;
            _historyIndex = _history.Count - 1;
        }
        else if (_historyIndex > 0)
        {
            _historyIndex--;
        }
        else
        {
            return false;
        }

        _text = _history[_historyIndex];
        _cursor = _text.Length;
        return true;
    }

    /// <summary>向下翻历史（DownArrow）；到底部时恢复草稿。</summary>
    public bool HistoryNext()
    {
        ClearCompletion();
        if (_historyIndex == -1) return false;

        if (_historyIndex < _history.Count - 1)
        {
            _historyIndex++;
            _text = _history[_historyIndex];
        }
        else
        {
            _historyIndex = -1;
            _text = _draft;
        }

        _cursor = _text.Length;
        return true;
    }

    /// <summary>
    /// 执行一次 Tab 补全：唯一命中直接补全；多个命中先补公共前缀，再次按 Tab 轮流切换候选。
    /// </summary>
    public bool Complete()
    {
        if (_completer is null) return false;

        // 连续 Tab：在已缓存的候选列表里循环。
        if (_completionCandidates is { Count: > 1 })
        {
            _completionIndex = (_completionIndex + 1) % _completionCandidates.Count;
            _text = _completionCandidates[_completionIndex];
            _cursor = _text.Length;
            return true;
        }

        var candidates = _completer(_text);
        if (candidates.Count == 0) return false;

        if (candidates.Count == 1)
        {
            _text = candidates[0];
            _cursor = _text.Length;
            ClearCompletion();
            return true;
        }

        _completionCandidates = candidates;
        var prefix = LongestCommonPrefix(candidates);
        if (prefix.Length > _text.Length)
        {
            _text = prefix;
            _cursor = _text.Length;
            _completionIndex = -1;
            return true;
        }

        _completionIndex = 0;
        _text = candidates[0];
        _cursor = _text.Length;
        return true;
    }

    /// <summary>
    /// 当光标停在行尾且输入以 <c>/</c> 开头时，返回可按 Tab 接受的补全后缀预览（淡灰幽灵提示）。
    /// </summary>
    public string? GetGhostSuffix()
    {
        if (_completer is null || _cursor != _text.Length || !_text.StartsWith('/'))
            return null;

        var candidates = _completer(_text);
        if (candidates.Count == 0) return null;

        var first = candidates[0];
        if (first.Length <= _text.Length
            || !first.StartsWith(_text, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return first[_text.Length..];
    }

    /// <summary>
    /// 结合提示符与可用列宽生成单行视口（不超 <c>width - 1</c> 列，杜绝折行撞到底栏），
    /// 并返回光标 1-based 显示列号。
    /// </summary>
    public (string DisplayLine, int CursorColumn) RenderViewport(string prompt, int width)
    {
        if (width <= 1) return (prompt + _text, DisplayWidth.Of(prompt) + DisplayWidth.Of(_text[.._cursor]) + 1);

        var maxCols = width - 1;
        var promptCols = DisplayWidth.Of(prompt);
        var textBudget = Math.Max(1, maxCols - promptCols);

        // 按 Rune 切分文本，记录每个 Rune 的起始 UTF-16 索引与显示宽度。
        var runes = new List<(int CharIndex, string Slice, int Width)>();
        var pos = 0;
        foreach (var rune in _text.EnumerateRunes())
        {
            var slice = rune.ToString();
            runes.Add((pos, slice, DisplayWidth.Of(rune)));
            pos += slice.Length;
        }

        // 找到光标对应的 Rune 索引（0..runes.Count）。
        var cursorRune = runes.Count;
        for (var i = 0; i < runes.Count; i++)
        {
            if (runes[i].CharIndex >= _cursor)
            {
                cursorRune = i;
                break;
            }
        }

        // 确定视口起点：保证光标落在视口内，且尽量多展示光标左侧内容。
        var startRune = 0;
        var widthBeforeCursor = 0;
        for (var i = 0; i < cursorRune; i++)
            widthBeforeCursor += runes[i].Width;

        // 预留 1 列给行尾光标自身。
        var leftLimit = Math.Max(0, textBudget - 1);
        while (widthBeforeCursor > leftLimit && startRune < cursorRune)
        {
            widthBeforeCursor -= runes[startRune].Width;
            startRune++;
        }

        var builder = new StringBuilder(prompt);
        var used = 0;
        var cursorOffset = 0;
        for (var i = startRune; i < runes.Count; i++)
        {
            if (i == cursorRune) cursorOffset = used;
            if (used + runes[i].Width > textBudget) break;
            builder.Append(runes[i].Slice);
            used += runes[i].Width;
        }

        if (cursorRune == runes.Count) cursorOffset = used;

        return (builder.ToString(), promptCols + cursorOffset + 1);
    }

    private void ClearCompletion()
    {
        _completionCandidates = null;
        _completionIndex = -1;
    }

    private static string LongestCommonPrefix(IReadOnlyList<string> items)
    {
        var prefix = items[0];
        for (var i = 1; i < items.Count; i++)
        {
            var item = items[i];
            var len = 0;
            var max = Math.Min(prefix.Length, item.Length);
            while (len < max && char.ToLowerInvariant(prefix[len]) == char.ToLowerInvariant(item[len]))
                len++;
            prefix = prefix[..len];
            if (prefix.Length == 0) break;
        }

        return prefix;
    }
}

/// <summary>
/// REPL 交互式行输入器：在真实富终端下启用行编辑、上下键历史与斜杠命令 Tab 补全；
/// 重定向或 Plain 档无条件退回 <see cref="Console.ReadLine"/>，保持逐字兼容。
/// </summary>
internal sealed class LineEditor
{
    private readonly LineEditBuffer _buffer;

    public LineEditor(Func<string, IReadOnlyList<string>>? completer = null)
    {
        _buffer = new LineEditBuffer(completer);
    }

    /// <summary>
    /// 读取一行用户输入；EOF / Ctrl+D 返回 null。
    /// </summary>
    public string? ReadLine(LiveRegion liveRegion, string prompt = "> ")
    {
        liveRegion.RefreshSize();

        // 非交互 / 重定向 / Plain 档：原样走 Console.ReadLine，绝不改变 82 套检查行为。
        if (Console.IsInputRedirected
            || Output.Capability.IsRedirected
            || !Output.Capability.SupportsDecoration)
        {
            if (!liveRegion.BeginPrompt(prompt))
                Output.Text(prompt);
            return Console.ReadLine();
        }

        var anchored = liveRegion.BeginPrompt(prompt);
        if (!anchored) Output.Text(prompt);

        _buffer.Reset();
        var prevWidth = liveRegion.Width > 0 ? liveRegion.Width : Output.Capability.Width;

        while (true)
        {
            ConsoleKeyInfo key;
            try
            {
                key = Console.ReadKey(intercept: true);
            }
            catch (InvalidOperationException)
            {
                // 某些非标准终端不支持 ReadKey：平滑降级到 ReadLine。
                return Console.ReadLine();
            }

            if (liveRegion.RefreshSize())
            {
                prevWidth = liveRegion.Width > 0 ? liveRegion.Width : Output.Capability.Width;
            }

            if (key.Key == ConsoleKey.Enter)
            {
                var result = _buffer.Text;
                _buffer.AddHistory(result);
                if (!anchored) Output.Line();
                return result;
            }

            // Ctrl+D：空行表示 EOF（与 Unix shell 一致）；非空时删除光标后字符。
            if (key.Key == ConsoleKey.D && key.Modifiers.HasFlag(ConsoleModifiers.Control))
            {
                if (_buffer.Text.Length == 0)
                {
                    if (!anchored) Output.Line();
                    return null;
                }

                _buffer.Delete();
            }
            else if (key.Key == ConsoleKey.LeftArrow) _buffer.MoveLeft();
            else if (key.Key == ConsoleKey.RightArrow) _buffer.MoveRight();
            else if (key.Key == ConsoleKey.Home
                || (key.Key == ConsoleKey.A && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
                _buffer.MoveHome();
            else if (key.Key == ConsoleKey.End
                || (key.Key == ConsoleKey.E && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
                _buffer.MoveEnd();
            else if (key.Key == ConsoleKey.UpArrow
                || (key.Key == ConsoleKey.P && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
                _buffer.HistoryPrevious();
            else if (key.Key == ConsoleKey.DownArrow
                || (key.Key == ConsoleKey.N && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
                _buffer.HistoryNext();
            else if (key.Key == ConsoleKey.Backspace) _buffer.Backspace();
            else if (key.Key == ConsoleKey.Delete) _buffer.Delete();
            else if (key.Key == ConsoleKey.U && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                _buffer.KillToStart();
            else if (key.Key == ConsoleKey.K && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                _buffer.KillToEnd();
            else if (key.Key == ConsoleKey.W && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                _buffer.KillPreviousWord();
            else if (key.Key == ConsoleKey.Tab) _buffer.Complete();
            else if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
            {
                _buffer.Insert(key.KeyChar);
            }
            else
            {
                continue;
            }

            var width = liveRegion.Width > 0 ? liveRegion.Width : prevWidth;
            var (displayLine, cursorCol) = _buffer.RenderViewport(prompt, width);
            var ghost = _buffer.GetGhostSuffix();

            if (anchored && liveRegion.IsAnchored)
            {
                liveRegion.RenderPromptEdit(displayLine, cursorCol, ghost);
            }
            else
            {
                // 非锚定（Narrow / 高度未知）：行首清行重画并定位列。
                var safeCol = Math.Clamp(cursorCol, 1, Math.Max(1, width - 1));
                var styled = LiveRegion.FormatPromptWithGhost(displayLine, ghost, width);
                Output.Control($"\r\u001b[2K{styled}\u001b[{safeCol}G");
            }
        }
    }
}
