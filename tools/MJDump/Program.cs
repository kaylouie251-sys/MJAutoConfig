// Throwaway reflection dump: loads assemblies reflection-only (no code runs) and prints
// type and member names so the plugin adapter only uses names that really exist.
// Usage: MJDump <assembly.dll> [--list <regex>] [<typeRegex> ...]
//   --list <regex> : print only full names of types matching regex
//   <typeRegex>    : print all members of types whose FullName matches regex
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

internal static class Program
{
    private const string KspRoot = @"C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program";

    private static readonly string[] SearchDirs =
    {
        Path.Combine(KspRoot, @"KSP_x64_Data\Managed"),
        Path.Combine(KspRoot, @"GameData\MechJeb2\Plugins"),
        Path.Combine(KspRoot, @"GameData\000_ClickThroughBlocker\Plugins"),
        Path.Combine(KspRoot, @"GameData\001_ToolbarControl\Plugins"),
        Path.Combine(KspRoot, @"GameData\000_Harmony"),
        Path.Combine(KspRoot, @"GameData\RealChute\Plugins"),
        Path.Combine(KspRoot, @"GameData\SpaceTuxLibrary\Plugins"),
    };

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                     BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static int Main(string[] args)
    {
        if (args.Length < 1) { Console.WriteLine("usage: MJDump <dll> [--list regex] [typeRegex...]"); return 1; }
        AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += Resolve;

        Assembly asm = Assembly.ReflectionOnlyLoadFrom(args[0]);
        Console.WriteLine($"# Assembly: {asm.FullName}");
        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--list" && i + 1 < args.Length)
            {
                var rx = new Regex(args[++i]);
                foreach (Type t in types.Where(t => rx.IsMatch(t.FullName ?? "")).OrderBy(t => t.FullName))
                    Console.WriteLine($"TYPE {Kind(t)} {t.FullName}");
                continue;
            }
            if (args[i] == "--ilall" && i + 1 < args.Length)
            {
                var tr = new Regex(args[++i]);
                foreach (Type t in types.Where(t => tr.IsMatch(t.FullName ?? "")))
                foreach (MethodBase m in t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)))
                    DumpIl(t, m);
                continue;
            }
            if (args[i] == "--il" && i + 2 < args.Length)
            {
                var tr = new Regex(args[++i]);
                string mname = args[++i];
                foreach (Type t in types.Where(t => tr.IsMatch(t.FullName ?? "")))
                foreach (MethodBase m in t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)).Where(m => m.Name == mname))
                    DumpIl(t, m);
                continue;
            }
            var trx = new Regex(args[i]);
            foreach (Type t in types.Where(t => trx.IsMatch(t.FullName ?? "")).OrderBy(t => t.FullName))
                DumpType(t);
        }
        return 0;
    }

    private static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        var name = new AssemblyName(e.Name);
        try { return Assembly.ReflectionOnlyLoad(e.Name); } catch { }
        foreach (string dir in SearchDirs)
        {
            string p = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(p)) return Assembly.ReflectionOnlyLoadFrom(p);
        }
        return null;
    }

    private static string Kind(Type t) => t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : "class";

    private static string N(Func<Type> f)
    {
        try { return Pretty(f()); } catch (Exception ex) { return "<unresolved:" + ex.GetType().Name + ">"; }
    }

    private static string Pretty(Type t)
    {
        if (t == null) return "null";
        if (!t.IsGenericType) return t.FullName ?? t.Name;
        string n = t.Name.Split('`')[0];
        return (t.Namespace != null ? t.Namespace + "." : "") + n + "<" + string.Join(",", t.GetGenericArguments().Select(Pretty)) + ">";
    }

    private static string Attrs(MemberInfo m)
    {
        try
        {
            var names = m.GetCustomAttributesData().Select(a => a.AttributeType.Name.Replace("Attribute", ""));
            string s = string.Join(",", names);
            return s.Length > 0 ? " [" + s + "]" : "";
        }
        catch { return ""; }
    }

    private static System.Collections.Generic.Dictionary<short, System.Reflection.Emit.OpCode> _ops;

    // Minimal IL listing: opcode names plus resolved member / string operands.
    private static void DumpIl(Type t, MethodBase m)
    {
        if (_ops == null)
            _ops = typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)).ToDictionary(o => o.Value);
        Console.WriteLine();
        Console.WriteLine($"IL {t.FullName}::{m.Name}({string.Join(", ", m.GetParameters().Select(p => N(() => p.ParameterType)))})");
        byte[] il = m.GetMethodBody()?.GetILAsByteArray();
        if (il == null) { Console.WriteLine("  <no body>"); return; }
        Module mod = m.Module;
        int pos = 0;
        while (pos < il.Length)
        {
            int at = pos;
            short code = il[pos++];
            if (code == 0xFE) code = (short)(0xFE00 | il[pos++]);
            if (!_ops.TryGetValue(code, out var op)) { Console.WriteLine($"  IL_{at:X4} ??{code:X}"); continue; }
            string operand = "";
            switch (op.OperandType)
            {
                case System.Reflection.Emit.OperandType.InlineNone: break;
                case System.Reflection.Emit.OperandType.ShortInlineBrTarget: operand = $"IL_{pos + 1 + (sbyte)il[pos]:X4}"; pos += 1; break;
                case System.Reflection.Emit.OperandType.ShortInlineI:
                case System.Reflection.Emit.OperandType.ShortInlineVar: operand = ((sbyte)il[pos]).ToString(); pos += 1; break;
                case System.Reflection.Emit.OperandType.InlineVar: operand = BitConverter.ToInt16(il, pos).ToString(); pos += 2; break;
                case System.Reflection.Emit.OperandType.InlineBrTarget: operand = $"IL_{pos + 4 + BitConverter.ToInt32(il, pos):X4}"; pos += 4; break;
                case System.Reflection.Emit.OperandType.InlineI: operand = BitConverter.ToInt32(il, pos).ToString(); pos += 4; break;
                case System.Reflection.Emit.OperandType.ShortInlineR: operand = BitConverter.ToSingle(il, pos).ToString(); pos += 4; break;
                case System.Reflection.Emit.OperandType.InlineI8: operand = BitConverter.ToInt64(il, pos).ToString(); pos += 8; break;
                case System.Reflection.Emit.OperandType.InlineR: operand = BitConverter.ToDouble(il, pos).ToString(); pos += 8; break;
                case System.Reflection.Emit.OperandType.InlineString:
                    try { operand = "\"" + mod.ResolveString(BitConverter.ToInt32(il, pos)) + "\""; } catch { operand = "<str>"; }
                    pos += 4; break;
                case System.Reflection.Emit.OperandType.InlineSwitch:
                    int n = BitConverter.ToInt32(il, pos); pos += 4 + 4 * n; operand = $"switch({n})"; break;
                default:
                    int tok = BitConverter.ToInt32(il, pos); pos += 4;
                    try
                    {
                        MemberInfo mi = mod.ResolveMember(tok, t.IsGenericType ? t.GetGenericArguments() : null,
                            m.IsGenericMethod ? m.GetGenericArguments() : null);
                        operand = (mi.DeclaringType != null ? N(() => mi.DeclaringType) + "::" : "") + mi.Name;
                    }
                    catch (Exception ex) { operand = $"<tok {tok:X8} {ex.GetType().Name}>"; }
                    break;
            }
            Console.WriteLine($"  IL_{at:X4} {op.Name} {operand}");
        }
    }

    private static void DumpType(Type t)
    {
        Console.WriteLine();
        Console.WriteLine($"TYPE {Kind(t)} {t.FullName} : {N(() => t.BaseType)}");
        if (t.IsEnum)
        {
            foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Static))
                Console.WriteLine($"  ENUM {f.Name} = {f.GetRawConstantValue()}");
            return;
        }
        foreach (FieldInfo f in t.GetFields(All).OrderBy(f => f.Name))
            Console.WriteLine($"  FIELD {(f.IsStatic ? "static " : "")}{(f.IsPublic ? "public" : "nonpublic")}{(f.IsInitOnly ? " readonly" : "")} {N(() => f.FieldType)} {f.Name}{Attrs(f)}");
        foreach (PropertyInfo p in t.GetProperties(All).OrderBy(p => p.Name))
        {
            MethodInfo g = p.GetGetMethod(true), s = p.GetSetMethod(true);
            string acc = (g != null ? (g.IsPublic ? "get" : "nonpublic-get") : "") + (s != null ? (s.IsPublic ? " set" : " nonpublic-set") : "");
            Console.WriteLine($"  PROP {N(() => p.PropertyType)} {p.Name} {{{acc}}}{Attrs(p)}");
        }
        foreach (MethodInfo m in t.GetMethods(All).Where(m => !m.IsSpecialName).OrderBy(m => m.Name))
        {
            string ps = string.Join(", ", m.GetParameters().Select(pp => N(() => pp.ParameterType) + " " + pp.Name));
            string gen = m.IsGenericMethodDefinition ? "<" + string.Join(",", m.GetGenericArguments().Select(a => a.Name)) + ">" : "";
            Console.WriteLine($"  METHOD {(m.IsStatic ? "static " : "")}{(m.IsPublic ? "public" : "nonpublic")} {N(() => m.ReturnType)} {m.Name}{gen}({ps})");
        }
        foreach (ConstructorInfo c in t.GetConstructors(All))
            Console.WriteLine($"  CTOR ({string.Join(", ", c.GetParameters().Select(pp => N(() => pp.ParameterType) + " " + pp.Name))})");
    }
}
