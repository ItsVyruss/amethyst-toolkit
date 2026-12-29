using System.Globalization;
using System.Text;

namespace Amethyst.Core.Playbooks;

/// <summary>A call such as <c>(New-AmReg 'KEY' 'NAME' 1 -Delete)</c>, kept as data.</summary>
public sealed record PsCall(string Name, IReadOnlyList<object?> Args, IReadOnlyDictionary<string, object?> Named)
{
    public bool Has(string parameter) => Named.ContainsKey(parameter);
}

/// <summary>A script block. Its text is kept and never run.</summary>
public sealed record PsBlock(string Text);

/// <summary>Something that isn't plain data, such as a pipeline. Kept as text; a check that needs it can't be made.</summary>
public sealed record PsUnknown(string Text);

/// <summary>A hashtable, with its keys in the order they were written.</summary>
public sealed class PsMap
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Keys { get; } = [];
    public object? this[string key]
    {
        get => _values.GetValueOrDefault(key);
        internal set { if (!_values.ContainsKey(key)) Keys.Add(key); _values[key] = value; }
    }
    public bool Has(string key) => _values.ContainsKey(key);
    public string Text(string key) => this[key] as string ?? "";
    public int Int(string key) => this[key] is long n ? (int)n : 0;
    /// <summary>The value as a list: a single value counts as a list of one, a missing one as empty.</summary>
    public List<object?> List(string key) => this[key] switch { null => [], List<object?> l => l, var v => [v] };
    public List<string> Strings(string key) => List(key).OfType<string>().ToList();
}

/// <summary>
/// Reads the data half of PowerShell: literals, arrays, hashtables, calls with literal arguments, and <c>foreach</c> over a
/// literal list. Playbooks keep what they change in files like that, and reading them says what the PC should look like.
/// <b>Nothing is ever run.</b> Anything else comes back as <see cref="PsBlock"/> or <see cref="PsUnknown"/>.
/// </summary>
public sealed class PsData
{
    private const int MaxDepth = 60;
    private readonly string _t;
    private readonly Dictionary<string, object?> _vars;
    private int _i, _depth;

    private PsData(string text, IReadOnlyDictionary<string, object?>? variables)
    {
        _t = text;
        _vars = variables == null ? new(StringComparer.OrdinalIgnoreCase) : new(variables, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The value assigned by the first top-level-looking <c>$name = …</c> line, or null when there is none.</summary>
    public static object? Assignment(string text, string name, IReadOnlyDictionary<string, object?>? variables = null)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^[ \t]*\$(script:)?" + System.Text.RegularExpressions.Regex.Escape(name) + @"[ \t]*=[ \t]*", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var p = new PsData(text, variables) { _i = m.Index + m.Length };
        return p.Value();
    }

    /// <summary>Every value of a file or block that is a list of statements. Statements that aren't data come back as <see cref="PsUnknown"/>.</summary>
    public static List<object?> Statements(string text, IReadOnlyDictionary<string, object?>? variables = null)
    {
        var p = new PsData(text, variables);
        var list = new List<object?>();
        p.ReadStatements(list, '\0');
        return list;
    }

    private char C => _i < _t.Length ? _t[_i] : '\0';
    private char Next => _i + 1 < _t.Length ? _t[_i + 1] : '\0';

    /// <summary>Spaces, backtick line continuations and comments; line breaks only when they don't end anything here.</summary>
    private void Skip(bool lines)
    {
        while (_i < _t.Length)
        {
            var c = _t[_i];
            if (c == '#') { while (_i < _t.Length && _t[_i] != '\n') _i++; }
            else if (c == '<' && Next == '#') { var end = _t.IndexOf("#>", _i, StringComparison.Ordinal); _i = end < 0 ? _t.Length : end + 2; }
            else if (c == '`' && (Next is '\r' or '\n')) { _i++; while (C is '\r' or '\n') _i++; }
            else if (c is ' ' or '\t' or '\uFEFF' || (lines && (c is '\r' or '\n'))) _i++;
            else break;
        }
    }

    private void ReadStatements(List<object?> into, char close)
    {
        if (++_depth > MaxDepth) throw new FormatException("Nested too deeply");
        while (true)
        {
            Skip(lines: true);
            while (C is ';' or ',') { _i++; Skip(lines: true); }
            if (_i >= _t.Length) break;
            if (C == close && close != '\0') { _i++; break; }
            var start = _i;
            if (Word("foreach")) ForEach(into);
            else if (char.IsLetter(C)) { var name = Bare(); into.Add(name.Contains('-') ? Call(name, '\0') : Unknown(start)); }
            else
            {
                var v = Value();
                // "$x | Where …" and the like: not data after all.
                Skip(lines: false);
                if (C is '|' or '.' or '=' or '-' or '+') v = Unknown(start);
                if (v is List<object?> l && _t[start] != '@') into.AddRange(l); else into.Add(v);
            }
            if (_i == start) _i++; // never stand still on something unexpected
        }
        _depth--;
    }

    private bool Word(string w)
    {
        if (string.Compare(_t, _i, w, 0, w.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
        var after = _i + w.Length < _t.Length ? _t[_i + w.Length] : ' ';
        return !char.IsLetterOrDigit(after) && after != '-';
    }

    private void ForEach(List<object?> into)
    {
        var start = _i;
        _i += "foreach".Length;
        Skip(lines: true);
        if (C != '(') { _i = start; into.Add(Unknown(start)); return; }
        _i++;
        Skip(lines: true);
        if (C != '$') { _i = start; into.Add(Unknown(start)); return; }
        _i++;
        var name = Bare();
        Skip(lines: true);
        if (!Word("in")) { _i = start; into.Add(Unknown(start)); return; }
        _i += 2;
        var source = Value();
        Skip(lines: true);
        var items = source is List<object?> l ? l : [source];
        if (C != ')' || items.Any(x => x is PsUnknown or PsBlock)) { _i = start; into.Add(Unknown(start)); return; }
        _i++;
        Skip(lines: true);
        if (C != '{') { _i = start; into.Add(Unknown(start)); return; }
        var body = Block();
        foreach (var item in items) into.AddRange(Statements(body, new Dictionary<string, object?>(_vars, StringComparer.OrdinalIgnoreCase) { [name] = item }));
    }

    /// <summary>One value, or a comma list of them.</summary>
    private object? Value()
    {
        var first = Single();
        Skip(lines: false);
        if (C != ',') return first;
        var list = new List<object?> { first };
        while (C == ',')
        {
            _i++;
            Skip(lines: true);
            list.Add(Single());
            Skip(lines: false);
        }
        return list;
    }

    private object? Single()
    {
        Skip(lines: true);
        var start = _i;
        switch (C)
        {
            case '\'': return Quoted();
            case '"': return DoubleQuoted();
            case '{': return new PsBlock(Block());
            case '@' when Next == '{': _i += 2; return Map();
            case '@' when Next == '(':
            {
                _i += 2;
                var list = new List<object?>();
                ReadStatements(list, ')');
                return list;
            }
            case '(':
            {
                _i++;
                Skip(lines: true);
                if (char.IsLetter(C))
                {
                    var name = Bare();
                    if (name.Contains('-')) return Call(name, ')');
                    _i = start;
                    return Unknown(start);
                }
                var v = Value();
                Skip(lines: true);
                if (C != ')') return Unknown(start);
                _i++;
                return v;
            }
            case '[': return Cast(start);
            case '$': return Variable(start);
        }
        if (char.IsDigit(C) || (C == '-' && char.IsDigit(Next))) return Number(start);
        return Unknown(start);
    }

    private PsMap Map()
    {
        if (++_depth > MaxDepth) throw new FormatException("Nested too deeply");
        var map = new PsMap();
        while (true)
        {
            Skip(lines: true);
            while (C == ';') { _i++; Skip(lines: true); }
            if (_i >= _t.Length) break;
            if (C == '}') { _i++; break; }
            var at = _i;
            var key = C == '\'' ? Quoted() : C == '"' ? DoubleQuoted() as string ?? "" : Bare();
            Skip(lines: true);
            if (key.Length == 0 || C != '=') { _i = Math.Max(_i, at); Unknown(_i); if (_i == at) _i++; continue; }
            _i++;
            Skip(lines: true);
            var start = _i;
            var value = Value();
            Skip(lines: false);
            // Anything still on the line ("$a + 1") makes it more than a literal.
            if (C is not (';' or '}' or '\r' or '\n' or '\0')) { _i = start; value = Unknown(start); }
            map[key] = value;
        }
        _depth--;
        return map;
    }

    private static readonly HashSet<string> WithValue = new(StringComparer.OrdinalIgnoreCase) { "Same", "UndoDeleteKey", "Type", "Value", "Key", "Name", "Kind", "Target", "Source" };

    /// <summary>The arguments of a call, up to <paramref name="close"/>, or up to the end of the statement when there is none.</summary>
    private object Call(string name, char close)
    {
        var start = _i;
        var args = new List<object?>();
        var named = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            Skip(lines: close != '\0');
            if (_i >= _t.Length) break;
            if (close != '\0' && C == close) { _i++; break; }
            if (close == '\0' && (C is ';' or '\r' or '\n' or '}' or ')')) break;
            if (C == '|') return Unknown(start, close);
            if (C == '-' && char.IsLetter(Next))
            {
                _i++;
                var p = Bare();
                named[p] = true;
                if (!WithValue.Contains(p)) continue;
                Skip(lines: close != '\0');
                named[p] = Value();
                continue;
            }
            var before = _i;
            args.Add(Value());
            if (_i == before) return Unknown(start, close);
        }
        return new PsCall(name, args, named);
    }

    private object? Cast(int start)
    {
        var depth = 0;
        var from = _i + 1;
        for (; _i < _t.Length; _i++)
        {
            if (_t[_i] == '[') depth++;
            else if (_t[_i] == ']' && --depth == 0) { _i++; break; }
        }
        var type = _t[from..Math.Max(from, _i - 1)].ToLowerInvariant();
        if (C is ':' or '.') return Unknown(start);
        var v = Single();
        if (v is PsUnknown or PsBlock) return v;
        switch (type)
        {
            case "byte[]":
            {
                var bytes = (v is List<object?> l ? l : [v]).Select(x => x is long n and >= 0 and <= 255 ? (int)n : -1).ToList();
                return bytes.Contains(-1) ? new PsUnknown(_t[start.._i]) : bytes.Select(b => (byte)b).ToArray();
            }
            case "string[]": return v is List<object?> ? v : new List<object?> { v };
            case "ordered" or "string" or "int" or "uint32" or "long": return v;
            default: return new PsUnknown(_t[start.._i]);
        }
    }

    private object? Variable(int start)
    {
        _i++;
        var name = Bare(colon: true);
        if (name.StartsWith("script:", StringComparison.OrdinalIgnoreCase)) name = name[7..];
        if (C is '.' or '[' or '(') return Unknown(start);
        return name.ToLowerInvariant() switch
        {
            "true" => true, "false" => false, "null" => null,
            _ => _vars.TryGetValue(name, out var v) ? v : new PsUnknown("$" + name),
        };
    }

    private object Number(int start)
    {
        var negative = C == '-';
        if (negative) _i++;
        long n;
        if (C == '0' && (Next is 'x' or 'X'))
        {
            var from = _i += 2;
            while (char.IsAsciiHexDigit(C)) _i++;
            if (!long.TryParse(_t.AsSpan(from, _i - from), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out n)) return Unknown(start);
        }
        else
        {
            var from = _i;
            while (char.IsDigit(C)) _i++;
            if (!long.TryParse(_t.AsSpan(from, _i - from), NumberStyles.None, CultureInfo.InvariantCulture, out n)) return Unknown(start);
        }
        if (char.IsLetterOrDigit(C) || C == '.') return Unknown(start);
        return negative ? -n : n;
    }

    private string Quoted()
    {
        var sb = new StringBuilder();
        for (_i++; _i < _t.Length; _i++)
        {
            if (_t[_i] != '\'') { sb.Append(_t[_i]); continue; }
            if (Next == '\'') { sb.Append('\''); _i++; continue; }
            _i++;
            break;
        }
        return sb.ToString();
    }

    /// <summary>Known <c>$variables</c> are filled in; a <c>$(…)</c> or an unknown one makes it no literal.</summary>
    private object DoubleQuoted()
    {
        var start = _i;
        var sb = new StringBuilder();
        var known = true;
        for (_i++; _i < _t.Length; _i++)
        {
            var c = _t[_i];
            if (c == '`' && _i + 1 < _t.Length) { sb.Append(_t[++_i] switch { 'n' => '\n', 't' => '\t', '0' => '\0', var x => x }); continue; }
            if (c == '"') { if (Next == '"') { sb.Append('"'); _i++; continue; } _i++; break; }
            if (c != '$') { sb.Append(c); continue; }
            if (Next == '(') { known = false; continue; }
            var from = _i + 1;
            var to = from;
            while (to < _t.Length && (char.IsLetterOrDigit(_t[to]) || _t[to] == '_')) to++;
            if (to == from) { sb.Append(c); continue; }
            if (_vars.TryGetValue(_t[from..to], out var v) && (v is string or long)) sb.Append(v); else known = false;
            _i = to - 1;
        }
        return known ? sb.ToString() : new PsUnknown(_t[start..Math.Min(_i, _t.Length)]);
    }

    private string Bare(bool colon = false)
    {
        var from = _i;
        while (char.IsLetterOrDigit(C) || C is '_' or '-' || (colon && C == ':')) _i++;
        return _t[from.._i];
    }

    /// <summary>The text between a matching pair of braces, quotes and comments respected.</summary>
    private string Block()
    {
        var from = ++_i;
        var depth = 1;
        while (_i < _t.Length)
        {
            if (!SkipQuotedOrComment())
            {
                if (_t[_i] == '{') depth++;
                else if (_t[_i] == '}' && --depth == 0) { _i++; return _t[from..(_i - 1)]; }
                _i++;
            }
        }
        return _t[from..];
    }

    private bool SkipQuotedOrComment()
    {
        switch (_t[_i])
        {
            case '\'': Quoted(); return true;
            case '"': DoubleQuoted(); return true;
            case '`': _i += 2; return true;
            case '#' when _i == 0 || char.IsWhiteSpace(_t[_i - 1]): while (_i < _t.Length && _t[_i] != '\n') _i++; return true;
            default: return false;
        }
    }

    /// <summary>Takes the rest of the statement as text, minding brackets, so one odd entry never spoils the others.</summary>
    private PsUnknown Unknown(int start, char close = '\0')
    {
        var depth = 0;
        while (_i < _t.Length)
        {
            if (SkipQuotedOrComment()) continue;
            var c = _t[_i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']')
            {
                if (depth == 0) { if (close == c) _i++; break; }
                depth--;
            }
            else if (depth == 0 && close == '\0' && (c is ';' or '\n')) break;
            _i++;
        }
        return new PsUnknown(_t[start..Math.Min(_i, _t.Length)].Trim());
    }
}
