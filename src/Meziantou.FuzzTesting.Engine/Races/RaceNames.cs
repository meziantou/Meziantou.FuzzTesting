namespace Meziantou.FuzzTesting.Engine.Races;

/// <summary>Gives the names of the source code to what the compiler generates (lambdas, async methods, captured variables...).</summary>
internal static class RaceNames
{
    /// <summary>"Ns.Type+&lt;&gt;c__DisplayClass2_0.&lt;Run&gt;b__0" => "Ns.Type.Run (lambda)".</summary>
    public static string GetMethod(string fullName)
    {
        var (types, name) = Split(fullName);
        if (name == "MoveNext" && types.Count > 0 && types[^1].StartsWith('<'))
        {
            // The body of an async method or an iterator is in its own type
            name = types[^1];
        }

        return string.Join('.', types.Where(type => !type.StartsWith('<')).Append(Simplify(name)));
    }

    /// <summary>"Ns.Type+&lt;&gt;c__DisplayClass2_0.count" => "Ns.Type.count (captured variable)".</summary>
    public static string GetMember(string fullName)
    {
        if (fullName.Length == 0)
            return "memory without a name";

        if (fullName.Contains(' ', StringComparison.Ordinal))
            return fullName; // A description, such as the element of an array

        var (types, name) = Split(fullName);
        var isCaptured = types.Count > 1 && types[^1].StartsWith('<');
        return string.Join('.', types.Where(type => !type.StartsWith('<')).Append(Simplify(name))) + (isCaptured ? " (captured variable)" : "");
    }

    private static (List<string> Types, string Name) Split(string fullName)
    {
        // The names between < and > can contain the separators
        var types = new List<string>();
        var (depth, start, lastDot) = (0, 0, -1);
        for (var i = 0; i < fullName.Length; i++)
        {
            switch (fullName[i])
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    depth--;
                    break;
                case '+' when depth == 0:
                    types.Add(fullName[start..i]);
                    start = i + 1;
                    lastDot = -1;
                    break;
                case '.' when depth == 0 && (i == 0 || fullName[i - 1] != '.'):
                    lastDot = i; // Not the second one of "Type..ctor"
                    break;
            }
        }

        if (lastDot < 0)
            return (types, fullName[start..]);

        types.Add(fullName[start..lastDot]);
        return (types, fullName[(lastDot + 1)..]);
    }

    private static string Simplify(string name)
    {
        if (!name.StartsWith('<'))
            return name;

        var depth = 0;
        for (var i = 0; i < name.Length; i++)
        {
            depth += name[i] switch
            {
                '<' => 1,
                '>' => -1,
                _ => 0,
            };
            if (depth != 0)
                continue;

            var inner = Simplify(name[1..i]);
            var suffix = name[(i + 1)..];
            if (suffix.StartsWith("b__", StringComparison.Ordinal))
                return inner + " (lambda)";

            if (suffix.StartsWith("g__", StringComparison.Ordinal))
                return inner + "." + suffix[3..].Split('|')[0];

            return inner.Length > 0 ? inner : suffix;
        }

        return name;
    }
}
