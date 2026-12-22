extern alias stubs;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEngine.Networking;
using Xunit;

namespace MemWard.WebGL.Tests
{
    /// <summary>
    /// CI compiles the shipped transport against stubs and runs it against a fake. Both have to declare the
    /// same API, or the tests would say nothing about what was compiled.
    /// </summary>
    public sealed class FakeEngineTests
    {
        private const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public static TheoryData<string> FakedTypes() => new TheoryData<string>(
            typeof(UnityWebRequest).Assembly.GetExportedTypes()
                .Where(t => t.Namespace!.StartsWith("UnityEngine", StringComparison.Ordinal))
                .Select(t => t.FullName!));

        [Theory]
        [MemberData(nameof(FakedTypes))]
        public void The_fake_declares_what_the_compile_check_stubs_declare(string name)
        {
            Type fake = typeof(UnityWebRequest).Assembly.GetType(name, throwOnError: true)!;
            Type stub = typeof(stubs::UnityEngine.Networking.UnityWebRequest).Assembly.GetType(name, throwOnError: true)!;

            Assert.Equal(Describe(stub), Describe(fake));
        }

        private static List<string> Describe(Type type)
        {
            var lines = new List<string>
            {
                "attributes " + (type.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.VisibilityMask)),
                "base " + type.BaseType,
                "interfaces " + string.Join(", ", type.GetInterfaces().Select(i => i.ToString()).Order()),
            };
            lines.AddRange(type.GetMembers(Declared).OfType<MethodBase>()
                .Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)
                .Select(m => (m.IsPublic ? "public " : "protected ")
                    + (m.IsStatic ? "static " : string.Empty)
                    + (m.IsVirtual && !m.IsFinal ? ((m as MethodInfo)?.GetBaseDefinition() == m ? "virtual " : "override ") : string.Empty)
                    + (m as MethodInfo)?.ReturnType + " " + m.Name
                    + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType + " " + p.Name)) + ")")
                .Order(StringComparer.Ordinal));
            if (type.IsEnum)
            {
                lines.AddRange(Enum.GetNames(type).Select(n => n + " = " + Convert.ToInt64(Enum.Parse(type, n), CultureInfo.InvariantCulture)));
            }

            return lines;
        }
    }
}
