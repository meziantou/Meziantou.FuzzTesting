using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Meziantou.FuzzTesting.Runtime;

/// <summary>
/// Generates strings that match a .NET regular expression, from its pattern. The pattern is parsed into a tree
/// (literals, character classes, groups, alternations, quantifiers, backreferences) and the tree is walked to build a
/// string. The translation is approximate (anchors, lookarounds and word boundaries generate nothing, Unicode
/// categories are sampled from a small set of characters): the callers check the strings with the real
/// <see cref="Regex"/>, so an approximation only costs a useless candidate.
/// </summary>
internal static class RegexGenerator
{
    private const int MaxCachedPatterns = 256;
    private const int MaxLength = 64;

    private const int MaxLiterals = 32;

    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), Node?> Cache = new();
    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options), IReadOnlyList<string>> LiteralCache = new();

    /// <summary>
    /// Returns a string matching the pattern, or <see langword="null"/> if the pattern is not supported. With
    /// <paramref name="minimal"/>, quantifiers repeat the minimum number of times and alternations take the first branch.
    /// </summary>
    public static string? Generate(string pattern, RegexOptions options, bool minimal, Random random)
    {
        var node = GetTree(pattern, options);
        if (node is null)
            return null;

        var context = new GenerationContext(minimal, random);
        return node.Generate(context) ? context.Builder.ToString() : null;
    }

    /// <summary>
    /// Returns the literal strings of the pattern (at least 2 characters): the runs of single characters of a
    /// concatenation, and the alternatives (<c>GET|POST</c> gives <c>GET</c> and <c>POST</c>). They are added to the
    /// dictionary, so the mutations can combine them. Empty when the pattern is not supported.
    /// </summary>
    public static IReadOnlyList<string> GetLiterals(string pattern, RegexOptions options)
    {
        if (LiteralCache.TryGetValue((pattern, options), out var literals))
            return literals;

        var node = GetTree(pattern, options);
        var result = new List<string>();
        if (node is not null)
        {
            var run = new StringBuilder();
            CollectLiterals(node, run, result);
            Flush(run, result);
        }

        if (LiteralCache.Count >= MaxCachedPatterns)
        {
            LiteralCache.Clear();
        }

        LiteralCache[(pattern, options)] = result;
        return result;

        static void CollectLiterals(Node node, StringBuilder run, List<string> result)
        {
            switch (node)
            {
                case CharNode { Characters.SingleChar: { } c }:
                    run.Append(c);
                    break;

                case EmptyNode:
                    // Anchors and lookarounds don't consume characters: the run goes on (^abc, abc)
                    break;

                case ConcatNode concat:
                    foreach (var child in concat.Nodes)
                    {
                        CollectLiterals(child, run, result);
                    }

                    break;

                case CaptureNode capture:
                    CollectLiterals(capture.Inner, run, result);
                    break;

                case AlternationNode alternation:
                    Flush(run, result);
                    foreach (var alternative in alternation.Alternatives)
                    {
                        CollectLiterals(alternative, run, result);
                        Flush(run, result);
                    }

                    break;

                case RepeatNode repeat:
                    Flush(run, result);
                    CollectLiterals(repeat.Inner, run, result);
                    Flush(run, result);
                    break;

                default:
                    Flush(run, result);
                    break;
            }
        }

        static void Flush(StringBuilder run, List<string> result)
        {
            if (run.Length >= 2 && result.Count < MaxLiterals)
            {
                var literal = run.ToString();
                if (!result.Contains(literal, StringComparer.Ordinal))
                {
                    result.Add(literal);
                }
            }

            run.Clear();
        }
    }

    internal static Node? GetTree(string pattern, RegexOptions options)
    {
        if (Cache.TryGetValue((pattern, options), out var node))
            return node;

        try
        {
            node = new Parser(pattern, options).Parse();
        }
        catch (FormatException)
        {
            node = null;
        }

        if (Cache.Count >= MaxCachedPatterns)
        {
            Cache.Clear();
        }

        Cache[(pattern, options)] = node;
        return node;
    }

    internal sealed class GenerationContext(bool minimal, Random random)
    {
        public bool Minimal { get; } = minimal;

        public Random Random { get; } = random;

        public StringBuilder Builder { get; } = new();

        public Dictionary<string, string> Captures { get; } = new(StringComparer.Ordinal);

        public bool Append(char c)
        {
            if (Builder.Length >= MaxLength)
                return false;

            Builder.Append(c);
            return true;
        }

        public bool Append(string value)
        {
            if (Builder.Length + value.Length > MaxLength)
                return false;

            Builder.Append(value);
            return true;
        }
    }

    internal abstract class Node
    {
        /// <summary>Appends a matching string; returns <see langword="false"/> when the string is too long.</summary>
        public abstract bool Generate(GenerationContext context);
    }

    private sealed class EmptyNode : Node
    {
        public static EmptyNode Instance { get; } = new();

        public override bool Generate(GenerationContext context) => true;
    }

    private sealed class CharNode(CharClass characters) : Node
    {
        public CharClass Characters => characters;

        public override bool Generate(GenerationContext context)
        {
            var c = characters.Pick(context.Minimal ? null : context.Random);
            return c is not null && context.Append(c.Value);
        }
    }

    private sealed class ConcatNode(List<Node> nodes) : Node
    {
        public List<Node> Nodes => nodes;

        public override bool Generate(GenerationContext context)
        {
            foreach (var node in nodes)
            {
                if (!node.Generate(context))
                    return false;
            }

            return true;
        }
    }

    private sealed class AlternationNode(List<Node> alternatives) : Node
    {
        public List<Node> Alternatives => alternatives;

        public override bool Generate(GenerationContext context)
        {
            var index = context.Minimal ? 0 : context.Random.Next(alternatives.Count);
            return alternatives[index].Generate(context);
        }
    }

    private sealed class RepeatNode(Node node, int min, int max) : Node
    {
        public Node Inner => node;

        public override bool Generate(GenerationContext context)
        {
            var count = min;
            if (!context.Minimal && max > min)
            {
                count += context.Random.Next(Math.Min(max - min, 3) + 1);
            }

            for (var i = 0; i < count; i++)
            {
                if (!node.Generate(context))
                    return false;
            }

            return true;
        }
    }

    private sealed class CaptureNode(Node node, string? number, string? name) : Node
    {
        public Node Inner => node;

        public override bool Generate(GenerationContext context)
        {
            var start = context.Builder.Length;
            if (!node.Generate(context))
                return false;

            var value = context.Builder.ToString(start, context.Builder.Length - start);
            if (number is not null)
                context.Captures[number] = value;

            if (name is not null)
                context.Captures[name] = value;

            return true;
        }
    }

    private sealed class BackreferenceNode(string group) : Node
    {
        public override bool Generate(GenerationContext context) => context.Append(context.Captures.GetValueOrDefault(group, ""));
    }

    /// <summary>A set of characters: ranges and categories, possibly negated, minus another set.</summary>
    internal sealed class CharClass
    {
        // The characters tried for negated sets and categories: printable ASCII first, then a few others
        private static readonly char[] Pool = CreatePool();

        private readonly List<(char Low, char High)> _ranges = [];
        private readonly List<Func<char, bool>> _categories = [];

        public bool Negated { get; set; }

        public CharClass? Subtraction { get; set; }

        public bool IgnoreCase { get; set; }

        /// <summary>The character, when the set is exactly one character (case-insensitive sets are kept as written).</summary>
        public char? SingleChar => !Negated && Subtraction is null && _categories.Count == 0 && _ranges.Count == 1 && _ranges[0].Low == _ranges[0].High ? _ranges[0].Low : null;

        public static CharClass Single(char c, bool ignoreCase) => new CharClass { IgnoreCase = ignoreCase }.AddRange(c, c);

        public static CharClass Any(bool singleline)
        {
            var result = new CharClass { Negated = !singleline };
            if (!singleline)
            {
                result.AddRange('\n', '\n');
            }
            else
            {
                result.AddRange('\0', char.MaxValue);
            }

            return result;
        }

        public CharClass AddRange(char low, char high)
        {
            _ranges.Add((low, high));
            return this;
        }

        public CharClass AddCategory(Func<char, bool> category)
        {
            _categories.Add(category);
            return this;
        }

        public bool Contains(char c)
        {
            var found = ContainsCore(c) || (IgnoreCase && (ContainsCore(char.ToLowerInvariant(c)) || ContainsCore(char.ToUpperInvariant(c))));
            if (found == Negated)
                return false;

            return Subtraction is null || !Subtraction.Contains(c);
        }

        private bool ContainsCore(char c)
        {
            foreach (var (low, high) in _ranges)
            {
                if (c >= low && c <= high)
                    return true;
            }

            foreach (var category in _categories)
            {
                if (category(c))
                    return true;
            }

            return false;
        }

        /// <summary>Returns a character of the set: the first one when <paramref name="random"/> is null.</summary>
        public char? Pick(Random? random)
        {
            // Explicit ranges are the most likely to be what the pattern wants: try them first
            if (!Negated && _ranges.Count > 0)
            {
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    var (low, high) = _ranges[random?.Next(_ranges.Count) ?? 0];
                    if (random is null)
                    {
                        // Prefer a printable character of the range
                        var printable = (char)Math.Max((int)low, ' ');
                        var c = printable <= high && printable < 0x7F ? printable : low;
                        if (Contains(c))
                            return c;
                    }
                    else
                    {
                        var span = Math.Min(high - low, 0x7F);
                        var c = (char)(low + random.Next(span + 1));
                        if (Contains(c))
                            return c;
                    }
                }
            }

            var start = random?.Next(Pool.Length) ?? 0;
            for (var i = 0; i < Pool.Length; i++)
            {
                var c = Pool[(start + i) % Pool.Length];
                if (Contains(c))
                    return c;
            }

            return null;
        }

        private static char[] CreatePool()
        {
            var result = new List<char>();
            for (var c = 'a'; c <= 'z'; c++) result.Add(c);
            for (var c = 'A'; c <= 'Z'; c++) result.Add(c);
            for (var c = '0'; c <= '9'; c++) result.Add(c);
            for (var c = ' '; c < 0x7F; c++)
            {
                if (!char.IsLetterOrDigit(c))
                    result.Add(c);
            }

            result.AddRange(['\t', '\n', '\r', '\u00E9', '\u00DF', '\u03A9', '\u0416', '\u4E2D', '\u0663', '\u00A0', '\u0300', '\u2028', '\u20AC', '\u0001']);
            return [.. result];
        }
    }

    /// <summary>Parses the regular subset of the .NET syntax, plus backreferences.</summary>
    private sealed class Parser(string pattern, RegexOptions options)
    {
        private int _position;
        private int _groupNumber;
        private bool _ignoreCase = options.HasFlag(RegexOptions.IgnoreCase);
        private bool _singleline = options.HasFlag(RegexOptions.Singleline);
        private bool _ignoreWhitespace = options.HasFlag(RegexOptions.IgnorePatternWhitespace);
        private readonly bool _explicitCapture = options.HasFlag(RegexOptions.ExplicitCapture);
        private readonly bool _ecmaScript = options.HasFlag(RegexOptions.ECMAScript);

        public Node Parse()
        {
            var node = ParseAlternation();
            if (_position < pattern.Length)
                throw new FormatException("Unexpected ')'");

            return node;
        }

        private Node ParseAlternation()
        {
            var alternatives = new List<Node> { ParseConcatenation() };
            while (Peek() == '|')
            {
                _position++;
                alternatives.Add(ParseConcatenation());
            }

            return alternatives.Count == 1 ? alternatives[0] : new AlternationNode(alternatives);
        }

        private Node ParseConcatenation()
        {
            var nodes = new List<Node>();
            while (true)
            {
                SkipIgnoredWhitespace();
                var c = Peek();
                if (c is null or '|' or ')')
                    break;

                var atom = ParseAtom();
                SkipIgnoredWhitespace();
                atom = ParseQuantifiers(atom);
                nodes.Add(atom);
            }

            return nodes.Count == 1 ? nodes[0] : new ConcatNode(nodes);
        }

        private Node ParseQuantifiers(Node atom)
        {
            while (true)
            {
                int min, max;
                switch (Peek())
                {
                    case '*':
                        _position++;
                        (min, max) = (0, int.MaxValue);
                        break;
                    case '+':
                        _position++;
                        (min, max) = (1, int.MaxValue);
                        break;
                    case '?':
                        _position++;
                        (min, max) = (0, 1);
                        break;
                    case '{' when TryParseBraces(out min, out max):
                        break;
                    default:
                        return atom;
                }

                // Lazy quantifier
                if (Peek() == '?')
                {
                    _position++;
                }

                if (min > MaxLength)
                    throw new FormatException("Repetition too large");

                atom = new RepeatNode(atom, min, max);
                SkipIgnoredWhitespace();
            }
        }

        private bool TryParseBraces(out int min, out int max)
        {
            // {n}, {n,}, {n,m}; anything else is a literal '{'
            var start = _position;
            _position++;
            min = ParseNumber();
            max = min;
            if (min < 0)
            {
                _position = start;
                return false;
            }

            if (Peek() == ',')
            {
                _position++;
                max = Peek() == '}' ? int.MaxValue : ParseNumber();
                if (max < 0)
                {
                    _position = start;
                    return false;
                }
            }

            if (Peek() != '}')
            {
                _position = start;
                return false;
            }

            _position++;
            return true;
        }

        private int ParseNumber()
        {
            var start = _position;
            while (Peek() is >= '0' and <= '9')
                _position++;

            if (start == _position)
                return -1;

            return int.TryParse(pattern.AsSpan(start, _position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
        }

        private Node ParseAtom()
        {
            var c = pattern[_position++];
            switch (c)
            {
                case '(':
                    return ParseGroup();
                case '[':
                    return new CharNode(ParseClass());
                case '.':
                    return new CharNode(CharClass.Any(_singleline));
                case '^':
                case '$':
                    return EmptyNode.Instance;
                case '\\':
                    return ParseEscape();
                case '*' or '+' or '?':
                    throw new FormatException("Quantifier without operand");
                default:
                    return new CharNode(CharClass.Single(c, _ignoreCase));
            }
        }

        private Node ParseGroup()
        {
            if (Peek() != '?')
            {
                var number = _explicitCapture ? null : (++_groupNumber).ToString(CultureInfo.InvariantCulture);
                return CloseGroup(number is null ? ParseAlternation() : new CaptureNode(ParseAlternation(), number, null));
            }

            _position++;
            var c = Next();
            switch (c)
            {
                case ':':
                case '>':
                    return CloseGroup(ParseAlternation());

                case '=':
                case '!':
                    // Lookahead: not generated, the candidate is checked with the real regex
                    ParseAlternation();
                    CloseGroup(EmptyNode.Instance);
                    return EmptyNode.Instance;

                case '#':
                    while (Peek() is not null and not ')')
                        _position++;

                    return CloseGroup(EmptyNode.Instance);

                case '<' when Peek() is '=' or '!':
                    _position++;
                    ParseAlternation();
                    CloseGroup(EmptyNode.Instance);
                    return EmptyNode.Instance;

                case '<':
                case '\'':
                    {
                        var end = c == '<' ? '>' : '\'';
                        var name = ReadUntil(end);
                        if (name.Contains('-', StringComparison.Ordinal))
                            throw new FormatException("Balancing groups are not supported");

                        var number = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? name : null;
                        return CloseGroup(new CaptureNode(ParseAlternation(), number, number is null ? name : null));
                    }

                case '(':
                    throw new FormatException("Conditionals are not supported");

                default:
                    // Inline options: (?imnsx-imnsx) or (?imnsx-imnsx:...)
                    _position--;
                    var savedIgnoreCase = _ignoreCase;
                    var savedSingleline = _singleline;
                    var savedIgnoreWhitespace = _ignoreWhitespace;
                    var enable = true;
                    while (Peek() is { } option and not ':' and not ')')
                    {
                        _position++;
                        switch (option)
                        {
                            case '-': enable = false; break;
                            case 'i': _ignoreCase = enable; break;
                            case 's': _singleline = enable; break;
                            case 'x': _ignoreWhitespace = enable; break;
                            case 'm' or 'n': break;
                            default: throw new FormatException("Unknown group");
                        }
                    }

                    if (Next() == ')')
                        return EmptyNode.Instance; // The options apply to the rest of the enclosing group

                    var inner = ParseAlternation();
                    _ignoreCase = savedIgnoreCase;
                    _singleline = savedSingleline;
                    _ignoreWhitespace = savedIgnoreWhitespace;
                    return CloseGroup(inner);
            }
        }

        private Node CloseGroup(Node node)
        {
            if (Next() != ')')
                throw new FormatException("Missing ')'");

            return node;
        }

        private Node ParseEscape()
        {
            var c = Next() ?? throw new FormatException("Illegal \\ at end of pattern");
            switch (c)
            {
                case 'b' or 'B' or 'A' or 'z' or 'Z' or 'G':
                    return EmptyNode.Instance;

                case >= '1' and <= '9':
                    {
                        _position--;
                        var number = ParseNumber();
                        return new BackreferenceNode(number.ToString(CultureInfo.InvariantCulture));
                    }

                case 'k' when Peek() is '<' or '\'':
                    {
                        var end = Next() == '<' ? '>' : '\'';
                        return new BackreferenceNode(ReadUntil(end));
                    }

                default:
                    _position--;
                    return new CharNode(ParseClassEscape(inClass: false));
            }
        }

        /// <summary>Parses the escape after '\' as a set (a character, or a class like \d).</summary>
        private CharClass ParseClassEscape(bool inClass)
        {
            var c = Next() ?? throw new FormatException("Illegal \\ at end of pattern");
            switch (c)
            {
                case 'd': return new CharClass().AddCategory(IsDigit());
                case 'D': return new CharClass { Negated = true }.AddCategory(IsDigit());
                case 'w': return new CharClass().AddCategory(IsWordChar());
                case 'W': return new CharClass { Negated = true }.AddCategory(IsWordChar());
                case 's': return new CharClass().AddCategory(IsSpace());
                case 'S': return new CharClass { Negated = true }.AddCategory(IsSpace());
                case 'p' or 'P':
                    {
                        if (Next() != '{')
                            throw new FormatException("Incomplete \\p{X} character escape");

                        var category = GetCategory(ReadUntil('}'));
                        return new CharClass { Negated = c == 'P' }.AddCategory(category);
                    }

                default:
                    return CharClass.Single(ParseCharEscape(c, inClass), _ignoreCase);
            }
        }

        private char ParseCharEscape(char c, bool inClass)
        {
            switch (c)
            {
                case 't': return '\t';
                case 'n': return '\n';
                case 'r': return '\r';
                case 'f': return '\f';
                case 'v': return '\v';
                case 'a': return '\a';
                case 'e': return '\u001B';
                case 'b' when inClass: return '\b';
                case 'x': return (char)ParseHex(2);
                case 'u': return (char)ParseHex(4);
                case 'c':
                    {
                        var control = Next() ?? throw new FormatException("Missing control character");
                        return (char)(char.ToUpperInvariant(control) ^ 0x40);
                    }

                case '0':
                    {
                        var value = 0;
                        for (var i = 0; i < 2 && Peek() is >= '0' and <= '7'; i++)
                            value = (value * 8) + (Next()!.Value - '0');

                        return (char)value;
                    }

                default:
                    if (char.IsLetterOrDigit(c))
                        throw new FormatException("Unrecognized escape sequence \\" + c);

                    return c;
            }
        }

        private int ParseHex(int length)
        {
            if (_position + length > pattern.Length || !int.TryParse(pattern.AsSpan(_position, length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                throw new FormatException("Insufficient hexadecimal digits");

            _position += length;
            return value;
        }

        private CharClass ParseClass()
        {
            var result = new CharClass { IgnoreCase = _ignoreCase };
            if (Peek() == '^')
            {
                _position++;
                result.Negated = true;
            }

            var first = true;
            while (true)
            {
                var c = Next() ?? throw new FormatException("Unterminated [] set");
                if (c == ']' && !first)
                    return result;

                first = false;
                if (c == '-' && Peek() == '[')
                {
                    // Subtraction: [a-z-[aeiou]]
                    _position++;
                    result.Subtraction = ParseClass();
                    if (Next() != ']')
                        throw new FormatException("A subtraction must be the last element in a character class");

                    return result;
                }

                char low;
                if (c == '\\')
                {
                    var escaped = Peek() ?? throw new FormatException("Illegal \\ at end of pattern");
                    if (escaped is 'd' or 'D' or 'w' or 'W' or 's' or 'S' or 'p' or 'P')
                    {
                        var inner = ParseClassEscape(inClass: true);
                        result.AddCategory(inner.Contains);
                        continue;
                    }

                    _position++;
                    low = ParseCharEscape(escaped, inClass: true);
                }
                else
                {
                    low = c;
                }

                if (Peek() == '-' && _position + 1 < pattern.Length && pattern[_position + 1] != ']' && pattern[_position + 1] != '[')
                {
                    _position++;
                    var h = Next()!.Value;
                    var high = h == '\\' ? ParseCharEscape(Next() ?? throw new FormatException("Illegal \\ at end of pattern"), inClass: true) : h;
                    if (high < low)
                        throw new FormatException("[x-y] range in reverse order");

                    result.AddRange(low, high);
                }
                else
                {
                    result.AddRange(low, low);
                }
            }
        }

        private Func<char, bool> IsDigit() => _ecmaScript ? c => c is >= '0' and <= '9' : char.IsDigit;

        private Func<char, bool> IsWordChar()
        {
            if (_ecmaScript)
                return c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';

            return c => char.IsLetterOrDigit(c) || c is '_' or '\u200C' or '\u200D' || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.SpacingCombiningMark;
        }

        private Func<char, bool> IsSpace() => _ecmaScript ? c => c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v' : char.IsWhiteSpace;

        private static Func<char, bool> GetCategory(string name)
        {
            // General categories (L, Lu, Nd…); named blocks (IsGreek…) are not supported
            var categories = new List<UnicodeCategory>();
            foreach (var category in Enum.GetValues<UnicodeCategory>())
            {
                var abbreviation = GetAbbreviation(category);
                if (abbreviation == name || (name.Length == 1 && abbreviation[0] == name[0]))
                {
                    categories.Add(category);
                }
            }

            if (categories.Count == 0)
                throw new FormatException("Unsupported category " + name);

            return c => categories.Contains(char.GetUnicodeCategory(c));
        }

        private static string GetAbbreviation(UnicodeCategory category) => category switch
        {
            UnicodeCategory.UppercaseLetter => "Lu",
            UnicodeCategory.LowercaseLetter => "Ll",
            UnicodeCategory.TitlecaseLetter => "Lt",
            UnicodeCategory.ModifierLetter => "Lm",
            UnicodeCategory.OtherLetter => "Lo",
            UnicodeCategory.NonSpacingMark => "Mn",
            UnicodeCategory.SpacingCombiningMark => "Mc",
            UnicodeCategory.EnclosingMark => "Me",
            UnicodeCategory.DecimalDigitNumber => "Nd",
            UnicodeCategory.LetterNumber => "Nl",
            UnicodeCategory.OtherNumber => "No",
            UnicodeCategory.SpaceSeparator => "Zs",
            UnicodeCategory.LineSeparator => "Zl",
            UnicodeCategory.ParagraphSeparator => "Zp",
            UnicodeCategory.Control => "Cc",
            UnicodeCategory.Format => "Cf",
            UnicodeCategory.Surrogate => "Cs",
            UnicodeCategory.PrivateUse => "Co",
            UnicodeCategory.ConnectorPunctuation => "Pc",
            UnicodeCategory.DashPunctuation => "Pd",
            UnicodeCategory.OpenPunctuation => "Ps",
            UnicodeCategory.ClosePunctuation => "Pe",
            UnicodeCategory.InitialQuotePunctuation => "Pi",
            UnicodeCategory.FinalQuotePunctuation => "Pf",
            UnicodeCategory.OtherPunctuation => "Po",
            UnicodeCategory.MathSymbol => "Sm",
            UnicodeCategory.CurrencySymbol => "Sc",
            UnicodeCategory.ModifierSymbol => "Sk",
            UnicodeCategory.OtherSymbol => "So",
            _ => "Cn",
        };

        private string ReadUntil(char end)
        {
            var index = pattern.IndexOf(end, _position);
            if (index < 0)
                throw new FormatException("Missing " + end);

            var result = pattern[_position..index];
            _position = index + 1;
            return result;
        }

        private void SkipIgnoredWhitespace()
        {
            if (!_ignoreWhitespace)
                return;

            while (_position < pattern.Length)
            {
                var c = pattern[_position];
                if (char.IsWhiteSpace(c))
                {
                    _position++;
                }
                else if (c == '#')
                {
                    while (_position < pattern.Length && pattern[_position] != '\n')
                        _position++;
                }
                else
                {
                    break;
                }
            }
        }

        private char? Peek() => _position < pattern.Length ? pattern[_position] : null;

        private char? Next() => _position < pattern.Length ? pattern[_position++] : null;
    }
}
