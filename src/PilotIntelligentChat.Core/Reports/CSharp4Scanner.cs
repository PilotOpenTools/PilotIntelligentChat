using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PilotIntelligentChat.Core.Reports
{
    /// <summary>Замечание к скрипту отчёта; <see cref="Line"/> считается с 1 внутри самого скрипта, а не файла.</summary>
    public sealed class ScriptIssue
    {
        public ScriptIssue(int line, string code, string message)
        {
            Line = line;
            Code = code;
            Message = message;
        }

        public int Line { get; }
        public string Code { get; }
        public string Message { get; }
    }

    /// <summary>
    /// Скрипты отчётов Pilot компилирует DevExpress как C# 4: новее синтаксис не пройдёт, и отчёт не откроется.
    /// Сканер ищет типичные конструкции новее C# 4 (модель их пишет по привычке) и проверяет баланс скобок. Это не компилятор:
    /// он не находит все ошибки, но не должен ругаться на правильный код (образцы отчётов проходят без замечаний).
    /// </summary>
    public static class CSharp4Scanner
    {
        private sealed class Rule
        {
            public Rule(string code, string pattern, string message, RegexOptions options = RegexOptions.None)
            {
                Code = code;
                Regex = new Regex(pattern, options | RegexOptions.Compiled | RegexOptions.CultureInvariant);
                Message = message;
            }

            public string Code { get; }
            public Regex Regex { get; }
            public string Message { get; }
        }

        private static readonly Rule[] Rules =
        {
            new Rule("null-conditional", "\\?\\.(?=[A-Za-z_])|\\w\\?\\[", "Оператор «?.» или «?[]» (C# 6): проверь на null явно через if или «?:»."),
            new Rule("nameof", "\\bnameof\\s*\\(", "nameof (C# 6): напиши имя строкой."),
            new Rule("expression-bodied", "^\\s*(?:(?:public|private|protected|internal|static|override|virtual|sealed|abstract|readonly)\\s+)+[^;{}=]*?(?:\\)|\\w)\\s*=>", "Член с «=>» (C# 6): напиши тело в фигурных скобках с return.", RegexOptions.Multiline),
            new Rule("auto-property-initializer", "\\{\\s*get\\s*;\\s*(?:(?:private\\s+)?set\\s*;\\s*)?\\}\\s*=[^=>]", "Начальное значение автосвойства (C# 6): задай его в конструкторе."),
            new Rule("out-var", "\\bout\\s+var\\b", "«out var» (C# 7): объяви переменную заранее."),
            new Rule("is-pattern", "\\bis\\s+(?:not\\b|[A-Za-z_][\\w.<>\\[\\]]*\\s+[A-Za-z_]\\w*\\s*(?:\\)|&&|\\|\\||;|\\?|:|,))", "Сопоставление с образцом после is (C# 7/9): используй «as» и проверку на null."),
            new Rule("async-await", "\\b(?:async|await)\\b", "async/await (C# 5): в скриптах отчётов недоступны."),
            new Rule("null-coalescing-assignment", "\\?\\?=", "Оператор «??=» (C# 8)."),
            new Rule("default-literal", "\\bdefault\\s*[;,)]", "Литерал default без типа (C# 7.1): напиши default(Тип)."),
            new Rule("exception-filter", "\\)\\s*when\\s*\\(", "Фильтр исключений «when» (C# 6)."),
            new Rule("using-static", "\\busing\\s+static\\b", "using static (C# 6)."),
            new Rule("throw-expression", "(?:\\?\\?|\\?|:)\\s*throw\\b", "throw в выражении (C# 7): используй if и throw отдельной строкой."),
        };

        public static List<ScriptIssue> Scan(string script, bool allowAsync = false)
        {
            var issues = new List<ScriptIssue>();
            if (string.IsNullOrEmpty(script))
                return issues;

            var masked = Mask(script, issues);
            foreach (var rule in Rules)
                if (!(allowAsync && rule.Code == "async-await"))
                    foreach (Match match in rule.Regex.Matches(masked))
                        issues.Add(new ScriptIssue(LineAt(masked, match.Index + (rule.Code == "expression-bodied" ? match.Length - 1 : 0)), rule.Code, rule.Message));

            CheckBalance(masked, issues);
            return issues.OrderBy(i => i.Line).ToList();
        }

        /// <summary>Заменяет содержимое строк, символов и комментариев пробелами (переводы строк остаются), чтобы правила не срабатывали на тексте внутри них.</summary>
        internal static string Mask(string script, List<ScriptIssue> issues)
        {
            var result = new StringBuilder(script.Length);
            var i = 0;
            var line = 1;
            while (i < script.Length)
            {
                var c = script[i];
                var next = i + 1 < script.Length ? script[i + 1] : '\0';
                if (c == '/' && next == '/')
                {
                    while (i < script.Length && script[i] != '\n')
                    {
                        result.Append(script[i] == '\r' ? '\r' : ' ');
                        i++;
                    }
                }
                else if (c == '/' && next == '*')
                {
                    result.Append("  ");
                    i += 2;
                    while (i < script.Length && !(script[i] == '*' && i + 1 < script.Length && script[i + 1] == '/'))
                    {
                        if (script[i] == '\n')
                            line++;
                        result.Append(script[i] == '\n' || script[i] == '\r' ? script[i] : ' ');
                        i++;
                    }
                    if (i < script.Length)
                    {
                        result.Append("  ");
                        i += 2;
                    }
                }
                else if (c == '$' && (next == '"' || (next == '@' && i + 2 < script.Length && script[i + 2] == '"')) || c == '@' && next == '$' && i + 2 < script.Length && script[i + 2] == '"')
                {
                    issues.Add(new ScriptIssue(line, "string-interpolation", "Интерполяция строк $\"...\" (C# 6): используй string.Format или сложение строк."));
                    // пропускаем строку целиком, чтобы её текст не давал ложных срабатываний
                    var verbatim = c == '@' || next == '@';
                    i += verbatim ? 3 : 2;
                    result.Append(verbatim ? "   " : "  ");
                    while (i < script.Length)
                    {
                        if (verbatim && script[i] == '"' && i + 1 < script.Length && script[i + 1] == '"')
                        {
                            result.Append("  ");
                            i += 2;
                            continue;
                        }
                        if (!verbatim && script[i] == '\\' && i + 1 < script.Length)
                        {
                            result.Append("  ");
                            i += 2;
                            continue;
                        }
                        if (script[i] == '"')
                            break;
                        if (script[i] == '\n')
                            line++;
                        result.Append(script[i] == '\n' || script[i] == '\r' ? script[i] : ' ');
                        i++;
                    }
                    if (i < script.Length)
                    {
                        result.Append('"');
                        i++;
                    }
                }
                else if (c == '@' && next == '"')
                {
                    result.Append("@\"");
                    i += 2;
                    while (i < script.Length)
                    {
                        if (script[i] == '"' && i + 1 < script.Length && script[i + 1] == '"')
                        {
                            result.Append("  ");
                            i += 2;
                            continue;
                        }
                        if (script[i] == '"')
                            break;
                        if (script[i] == '\n')
                            line++;
                        result.Append(script[i] == '\n' || script[i] == '\r' ? script[i] : ' ');
                        i++;
                    }
                    if (i < script.Length)
                    {
                        result.Append('"');
                        i++;
                    }
                }
                else if (c == '"' || c == '\'')
                {
                    result.Append(c);
                    i++;
                    while (i < script.Length && script[i] != c && script[i] != '\n')
                    {
                        if (script[i] == '\\' && i + 1 < script.Length && script[i + 1] != '\n')
                        {
                            result.Append("  ");
                            i += 2;
                            continue;
                        }
                        result.Append(script[i] == '\r' ? '\r' : ' ');
                        i++;
                    }
                    if (i < script.Length && script[i] == c)
                    {
                        result.Append(c);
                        i++;
                    }
                }
                else
                {
                    if (c == '\n')
                        line++;
                    result.Append(c);
                    i++;
                }
            }
            return result.ToString();
        }

        private static void CheckBalance(string masked, List<ScriptIssue> issues)
        {
            var stack = new Stack<(char open, int line)>();
            var line = 1;
            foreach (var c in masked)
            {
                if (c == '\n')
                {
                    line++;
                    continue;
                }
                if (c == '{' || c == '(' || c == '[')
                    stack.Push((c, line));
                else if (c == '}' || c == ')' || c == ']')
                {
                    var expected = c == '}' ? '{' : c == ')' ? '(' : '[';
                    if (stack.Count == 0 || stack.Peek().open != expected)
                    {
                        issues.Add(new ScriptIssue(line, "brackets", "Скобка «" + c + "» не имеет пары."));
                        return;
                    }
                    stack.Pop();
                }
            }
            if (stack.Count > 0)
            {
                var open = stack.Peek();
                issues.Add(new ScriptIssue(open.line, "brackets", "Скобка «" + open.open + "» не закрыта."));
            }
        }

        private static int LineAt(string text, int index)
        {
            var line = 1;
            for (var i = 0; i < index && i < text.Length; i++)
                if (text[i] == '\n')
                    line++;
            return line;
        }
    }
}
