using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Testing;
using Xunit;
using Verify = Tvrmsmith.Analyzers.Tests.ReflectionAnalyzerTest;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>
/// <see cref="ChangedFileScope"/> silences a <c>NotConfigurable</c> rule only on an unchanged file
/// of a scoped build, and reports everywhere else. TVRM0009 is the rule under test, through both
/// of its report paths.
/// </summary>
public class ChangedFileScopeTests
{
    private const string Scoped = """
        build_property.TvrmsmithAnalyzersScopeToChanged = true
        tvrmsmith_scope_active = true

        """;

    private const string ChangedMark = """
        [/0/Test0.cs]
        tvrmsmith_changed_file = true

        """;

    private const string SetValue = """
        public class OrderTests
        {
            public void Arrange(Order order) =>
                {|#0:typeof(Order).GetProperty("Id")!.SetValue(order, 7)|};
        }

        public sealed class Order
        {
            public int Id { get; private set; }
        }
        """;

    private const string Accessor = """
        public static class OrderAccess
        {
            [{|#0:UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Id")|}]
            public static extern void SetId(Order order, int id);
        }

        public sealed class Order
        {
            public int Id { get; private set; }
        }
        """;

    private static DiagnosticResult Write(string api) =>
        Expect.Diagnostic(Descriptors.NoReflectionMemberWrite).WithLocation(0).WithArguments(api);

    [Fact]
    public Task ReportsOnAChangedFileOfAScopedBuild() =>
        Verify.UnderGlobalConfig(Scoped + ChangedMark, SetValue, Write("PropertyInfo.SetValue"));

    [Fact]
    public Task SilentOnAnUnchangedFileOfAScopedBuild() =>
        Verify.UnderGlobalConfig(Scoped, SetValue);

    [Fact]
    public Task SilentOnAnUnchangedFileOfAScopedBuildOnTheAttributePath() =>
        Verify.UnderGlobalConfig(Scoped, Accessor);

    [Fact]
    public Task ReportsOnAChangedFileOfAScopedBuildOnTheAttributePath() =>
        Verify.UnderGlobalConfig(Scoped + ChangedMark, Accessor, Write("UnsafeAccessor"));

    [Fact]
    public Task ReportsOnAnUnchangedFileWhenTheHookTurnsScopingOff() =>
        Verify.UnderGlobalConfig(
            """
            build_property.TvrmsmithAnalyzersScopeToChanged = false
            tvrmsmith_scope_active = true
            """,
            SetValue,
            Write("PropertyInfo.SetValue"));

    [Fact]
    public Task ReportsWhenTheScopeScriptDidNotRun() =>
        Verify.UnderGlobalConfig(
            "build_property.TvrmsmithAnalyzersScopeToChanged = true\n",
            SetValue,
            Write("PropertyInfo.SetValue"));
}
