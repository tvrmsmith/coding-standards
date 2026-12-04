using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Testing;
using Xunit;
using Verify = Tvrmsmith.Analyzers.Tests.ReflectionAnalyzerTest;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>TVRM0009 <c>no-reflection-member-write</c>.</summary>
/// <remarks>
/// Every snippet writes to <c>Order</c>, an entity whose <c>Id</c> only its own API may set: the
/// shape the rule exists for.
/// </remarks>
public class NoReflectionMemberWriteAnalyzerTests
{
    private const string Order = """

        public sealed class Order
        {
            private int _count;

            public int Id { get; private set; }

            public int Count => _count;

            public void Reset() { }
        }
        """;

    private static DiagnosticResult Write(string api) =>
        Expect.Diagnostic(Descriptors.NoReflectionMemberWrite).WithLocation(0).WithArguments(api);

    private static Task Fires(string body, string api) => Verify.Fires(InATest(body), Write(api));

    private static Task Silent(string body) => Verify.Silent(InATest(body));

    private static string InATest(string body) => $$"""
        public class OrderTests
        {
            public void Arrange(Order order, BindingFlags flags)
            {
                {{body}}
            }
        }
        {{Order}}
        """;

    [Fact]
    public Task FiresOnPropertyInfoSetValue() =>
        Fires("""{|#0:typeof(Order).GetProperty("Id")!.SetValue(order, 7)|};""", "PropertyInfo.SetValue");

    [Fact]
    public Task FiresOnFieldInfoSetValueOnAPrivateBackingField() =>
        Fires(
            """{|#0:typeof(Order).GetField("_count", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(order, 3)|};""",
            "FieldInfo.SetValue");

    [Fact]
    public Task FiresOnFieldInfoSetValueDirect() =>
        Fires(
            """{|#0:typeof(Order).GetField("_count")!.SetValueDirect(__makeref(order), 3)|};""",
            "FieldInfo.SetValueDirect");

    [Fact]
    public Task FiresOnPropertyDescriptorSetValue() =>
        Fires("""{|#0:TypeDescriptor.GetProperties(order)["Id"]!.SetValue(order, 7)|};""", "PropertyDescriptor.SetValue");

    [Fact]
    public Task FiresOnInvokingTheSetMethod() =>
        Fires(
            """{|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Invoke(order, new object[] { 7 });""",
            "PropertyInfo.SetMethod");

    [Theory]
    [InlineData("""{|#0:typeof(Order).GetProperty("Id")!.SetMethod|}?.Invoke(order, new object[] { 7 });""")]
    [InlineData("""var set = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.CreateDelegate<Action<Order, int>>();""")]
    [InlineData("""var set = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.CreateDelegate(typeof(Action<Order, int>));""")]
    [InlineData("""var pointer = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.MethodHandle.GetFunctionPointer();""")]
    [InlineData("""var setter = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.GetBaseDefinition();""")]
    [InlineData("""var isPublic = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|} is { IsPublic: true } setter;""")]
    [InlineData("""((MethodInfo){|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.ReturnParameter.Member).Invoke(order, new object[] { 7 });""")]
    [InlineData("""typeof(Order).Module.ResolveMethod({|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.MetadataToken)!.Invoke(order, new object[] { 7 });""")]
    [InlineData("""if ({|#0:typeof(Order).GetProperty("Id")!.SetMethod|} is { ReturnParameter.Member: MethodInfo setter }) setter.Invoke(order, new object[] { 7 });""")]
    [InlineData("""var parameters = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.GetParameters();""")]
    [InlineData("""typeof(Order).GetMethod({|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name)!.Invoke(order, new object[] { 7 });""")]
    [InlineData("""typeof(Order).InvokeMember({|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.ReturnParameter.Member.Name, BindingFlags.InvokeMethod, null, order, new object[] { 7 });""")]
    [InlineData("""var name = new string({|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name.ToCharArray());""")]
    [InlineData("""var buffer = new char[6]; {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name.CopyTo(0, buffer, 0, 6);""")]
    [InlineData("""var buffer = new char[6]; var copied = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name.TryCopyTo(buffer);""")]
    [InlineData("""foreach (var rune in {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name.EnumerateRunes()) { }""")]
    [InlineData("""var parameters = new ParameterInfo[1]; {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.GetParameters().CopyTo(parameters, 0);""")]
    [InlineData("""ref readonly char first = ref {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}!.Name.GetPinnableReference();""")]
    [InlineData("""var name = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}?.Name.AsSpan().ToString();""")]
    [InlineData("""var name = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}?.Name;""")]
    [InlineData("""var same = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}! == typeof(Order).GetMethod("Reset");""")]
    public Task FiresOnAMemberOfTheSetterThatRunsOrHandsItOn(string body) =>
        Fires(body, "PropertyInfo.SetMethod");

    [Fact]
    public Task FiresOnASetterCapturedByAPattern() =>
        Fires(
            """
            if ({|#0:typeof(Order).GetProperty("Id")!.SetMethod|} is { } setter)
                    {
                        setter.Invoke(order, new object[] { 7 });
                    }
            """,
            "PropertyInfo.SetMethod");

    [Theory]
    [InlineData("""((MethodInfo)({|#0:typeof(Order).GetProperty("Id")!.SetMethod|}.Should().Subject!)).Invoke(order, new object[] { 7 });""")]
    [InlineData("""var kept = {|#0:typeof(Order).GetProperty("Id")!.SetMethod|}?.Should().NotBeNull(); ((MethodInfo)kept!.Subject!).Invoke(order, new object[] { 7 });""")]
    public Task FiresOnASetterTakenBackFromItsAssertion(string body) =>
        Verify.Fires(InATest(body) + Assertions, Write("PropertyInfo.SetMethod"));

    [Fact]
    public Task FiresOnSetValueTakenAsADelegate() =>
        Fires(
            """
            Action<object?, object?> set = {|#0:typeof(Order).GetProperty("Id")!.SetValue|};
                    set(order, 7);
            """,
            "PropertyInfo.SetValue");

    /// <summary>The name the delegate is called with is unknown where it is taken.</summary>
    [Fact]
    public Task FiresOnGetMethodTakenAsADelegate() =>
        Fires(
            """
            Func<string, MethodInfo?> find = {|#0:typeof(Order).GetMethod|};
                    find("set_Id")!.Invoke(order, new object[] { 7 });
            """,
            "Type.GetMethod");

    [Fact]
    public Task FiresOnASetterFetchedWithGetSetMethodIntoALocal() =>
        Fires(
            """
            var setter = {|#0:typeof(Order).GetProperty("Id")!.GetSetMethod(true)|};
                    setter!.Invoke(order, new object[] { 7 });
            """,
            "PropertyInfo.GetSetMethod");

    [Fact]
    public Task FiresOnASetterFetchedByItsMethodName() =>
        Fires(
            """{|#0:typeof(Order).GetMethod("set_Id", BindingFlags.NonPublic | BindingFlags.Instance)|}!.Invoke(order, new object[] { 7 });""",
            "Type.GetMethod");

    [Fact]
    public Task FiresOnASetterFetchedByItsMethodNameInAnotherCase() =>
        Fires(
            """{|#0:typeof(Order).GetMethod("SET_Id", BindingFlags.IgnoreCase | BindingFlags.NonPublic | BindingFlags.Instance)|}!.Invoke(order, new object[] { 7 });""",
            "Type.GetMethod");

    [Fact]
    public Task FiresOnInvokeMemberWithSetProperty() =>
        Fires(
            """{|#0:typeof(Order).InvokeMember("Id", BindingFlags.SetProperty | BindingFlags.Instance | BindingFlags.NonPublic, null, order, new object[] { 7 })|};""",
            "Type.InvokeMember");

    [Fact]
    public Task FiresOnInvokeMemberWithSetField() =>
        Fires(
            """{|#0:typeof(Order).InvokeMember("_count", BindingFlags.SetField, null, order, new object[] { 3 })|};""",
            "Type.InvokeMember");

    /// <summary>Flags only known at run time cannot be shown to be a read.</summary>
    [Fact]
    public Task FiresOnInvokeMemberWithFlagsThatAreNotAConstant() =>
        Fires(
            """{|#0:typeof(Order).InvokeMember("Id", flags, null, order, new object[] { 7 })|};""",
            "Type.InvokeMember");

    [Fact]
    public Task FiresOnPopulateObjectMembers() =>
        Fires(
            """
            var members = FormatterServices.GetSerializableMembers(typeof(Order));
                    {|#0:FormatterServices.PopulateObjectMembers(order, members, new object[] { 3 })|};
            """,
            "FormatterServices.PopulateObjectMembers");

    [Fact]
    public Task FiresOnAnExpressionTreeAssigningAProperty() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var assign = {|#0:Expression.Assign(Expression.Property(target, "Id"), Expression.Constant(7))|};
            """,
            "Expression.Assign");

    [Fact]
    public Task FiresOnAnExpressionTreeAssigningAPropertyHeldAsAnExpression() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    Expression member = Expression.Property(target, "Id");
                    var assign = {|#0:Expression.Assign(member, Expression.Constant(7))|};
            """,
            "Expression.Assign");

    [Fact]
    public Task FiresOnAnExpressionTreeCompoundAssignmentToAField() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var add = {|#0:Expression.AddAssign(Expression.Field(target, "_count"), Expression.Constant(1))|};
            """,
            "Expression.AddAssign");

    [Fact]
    public Task FiresOnAnExpressionTreeAssignmentToATargetOfAGenericType() =>
        Verify.Fires(
            """
            public static class OrderExpressions
            {
                public static BinaryExpression Write<T>(T member, Expression value) where T : Expression =>
                    {|#0:Expression.Assign(member, value)|};
            }
            """ + Order,
            Write("Expression.Assign"));

    [Fact]
    public Task FiresOnAnExpressionTreeAssigningAnIndexer() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var assign = {|#0:Expression.Assign(Expression.Property(target, "Item", Expression.Constant(0)), Expression.Constant(7))|};
            """,
            "Expression.Assign");

    [Fact]
    public Task FiresOnAnExpressionTreeAssignmentToATargetConvertedByItsOwnOperator() =>
        Verify.Fires(
            """
            public sealed class MemberOf
            {
                private readonly Expression _member;

                public MemberOf(Expression member) => _member = member;

                public static implicit operator Expression(MemberOf wrapper) => wrapper._member;
            }

            public class OrderTests
            {
                public BinaryExpression Arrange(MemberOf member) =>
                    {|#0:Expression.Assign(member, Expression.Constant(7))|};
            }
            """ + Order,
            Write("Expression.Assign"));

    [Fact]
    public Task FiresOnAnExpressionTreeCallingASetterByName() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var call = {|#0:Expression.Call(target, "set_Id", null, Expression.Constant(7))|};
            """,
            "Expression.Call");

    [Fact]
    public Task FiresOnAnExpressionTreeCallingAStaticSetterByName() =>
        Fires(
            """var call = {|#0:Expression.Call(typeof(Order), "set_Current", null, Expression.Constant(7))|};""",
            "Expression.Call");

    [Fact]
    public Task FiresOnAnExpressionTreeCallingASetterByNameInAnotherCase() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var call = {|#0:Expression.Call(target, "SET_Id", null, Expression.Constant(7))|};
            """,
            "Expression.Call");

    [Fact]
    public Task FiresOnAnExpressionTreeCallingAMethodNameItCannotRead() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var name = flags.ToString();
                    var call = {|#0:Expression.Call(target, name, null, Expression.Constant(7))|};
            """,
            "Expression.Call");

    [Fact]
    public Task FiresOnACheckedCompoundAssignmentToAField() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var add = {|#0:Expression.AddAssignChecked(Expression.Field(target, "_count"), Expression.Constant(1))|};
            """,
            "Expression.AddAssignChecked");

    [Fact]
    public Task FiresOnMakeBinaryBuildingAnAssignment() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var assign = {|#0:Expression.MakeBinary(ExpressionType.Assign, Expression.Property(target, "Id"), Expression.Constant(7))|};
            """,
            "Expression.MakeBinary");

    [Fact]
    public Task FiresOnMakeBinaryWithANodeTypeItCannotRead() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var kind = (ExpressionType)flags;
                    var node = {|#0:Expression.MakeBinary(kind, Expression.Property(target, "Id"), Expression.Constant(7))|};
            """,
            "Expression.MakeBinary");

    [Fact]
    public Task FiresOnMakeUnaryBuildingAnIncrement() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var increment = {|#0:Expression.MakeUnary(ExpressionType.PreIncrementAssign, Expression.Field(target, "_count"), typeof(int))|};
            """,
            "Expression.MakeUnary");

    [Fact]
    public Task FiresOnRewritingAnAssignmentOntoAProperty() =>
        Fires(
            """
            var target = Expression.Parameter(typeof(Order));
                    var value = Expression.Constant(7);
                    var assign = Expression.Assign(Expression.Variable(typeof(int)), value);
                    var rewritten = {|#0:assign.Update(Expression.Property(target, "Id"), null, value)|};
            """,
            "BinaryExpression.Update");

    [Fact]
    public Task FiresOnExpressionBind() =>
        Fires(
            """var binding = {|#0:Expression.Bind(typeof(Order).GetProperty("Id")!, Expression.Constant(7))|};""",
            "Expression.Bind");

    [Fact]
    public Task FiresOnEmittingAFieldStore() =>
        Fires(
            """
            var il = new DynamicMethod("write", null, new[] { typeof(Order), typeof(int) }, typeof(Order)).GetILGenerator();
                    {|#0:il.Emit(OpCodes.Stfld, typeof(Order).GetField("_count", BindingFlags.NonPublic | BindingFlags.Instance)!)|};
            """,
            "ILGenerator.Emit(OpCodes.Stfld)");

    [Fact]
    public Task FiresOnAnUnsafeAccessorToAField() =>
        Verify.Fires(
            """
            public static class OrderAccess
            {
                [{|#0:UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_count")|}]
                public static extern ref int Count(Order order);
            }
            """ + Order,
            Write("UnsafeAccessor"));

    [Fact]
    public Task FiresOnAnUnsafeAccessorToAPropertySetter() =>
        Verify.Fires(
            """
            public static class OrderAccess
            {
                [{|#0:UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Id")|}]
                public static extern void SetId(Order order, int id);
            }
            """ + Order,
            Write("UnsafeAccessor"));

    /// <summary>The runtime binds an accessor's name exactly, so this one finds no setter.</summary>
    [Fact]
    public Task SilentOnAnUnsafeAccessorWhoseNameDiffersFromTheSetterInCase() =>
        Verify.Silent(
            """
            public static class OrderAccess
            {
                [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SET_Id")]
                public static extern void SetId(Order order, int id);
            }
            """ + Order);

    [Fact]
    public Task FiresOnAnUnsafeAccessorNamedAfterTheSetterItCalls() =>
        Verify.Fires(
            """
            public static class OrderAccess
            {
                [{|#0:UnsafeAccessor(UnsafeAccessorKind.Method)|}]
                public static extern void set_Id(Order order, int id);
            }
            """ + Order,
            Write("UnsafeAccessor"));

    [Fact]
    public Task SilentOnReadingThroughReflection() =>
        Silent("""var id = typeof(Order).GetProperty("Id")!.GetValue(order);""");

    [Fact]
    public Task SilentOnInvokeMemberWithGetProperty() =>
        Silent("""var id = typeof(Order).InvokeMember("Id", BindingFlags.GetProperty, null, order, null);""");

    /// <summary>The shape of a test that a property is read-only, which writes nothing.</summary>
    [Fact]
    public Task SilentOnNullTestsOfAFetchedSetter() =>
        Silent(
            """
            var property = typeof(Order).GetProperty("Id")!;
                    var readOnly = property.SetMethod is null;
                    var hasSetter = property.SetMethod is not null;
                    var noPublicSetter = property.GetSetMethod() == null;
                    var noSetterMethod = null == typeof(Order).GetMethod("set_Id");
                    var writable = property.CanWrite;
            """);

    [Fact]
    public Task SilentOnANullAssertionOfAFetchedSetter() =>
        Verify.Silent(
            """
            public class OrderTests
            {
                public void Arrange()
                {
                    typeof(Order).GetProperty("Id")!.SetMethod.Should().BeNull();
                    typeof(Order).GetProperty("Id")!.GetSetMethod(true).Should().NotBeNull();
                }
            }
            """ + Assertions + Order);

    private const string Assertions = """

        public static class ShouldExtensions
        {
            public static ObjectAssertions Should(this object? subject) => new(subject);
        }

        public sealed class ObjectAssertions(object? subject)
        {
            public object? Subject { get; } = subject;

            public ObjectAssertions BeNull() => this;

            public ObjectAssertions NotBeNull() => this;
        }
        """;

    /// <summary>The shape of a test that a property's setter is hidden, which writes nothing.</summary>
    [Fact]
    public Task SilentOnReadingTheMetadataOfAFetchedSetter() =>
        Verify.Silent(
            InATest(
            """
            var property = typeof(Order).GetProperty("Id")!;
                    var isPublic = property.SetMethod!.IsPublic;
                    var isPrivate = property.SetMethod?.IsPrivate == true;
                    var isInternal = property.GetSetMethod(true)!.IsAssembly;
                    var arity = typeof(Order).GetMethod("set_Id")!.GetParameters().Length;
                    var returns = property.SetMethod?.ReturnParameter.ParameterType;
                    var hidden = property.SetMethod is { IsPublic: false, IsStatic: false };
                    var voidReturn = property.SetMethod is { ReturnParameter.ParameterType.Name: "Void" };
                    var nameLength = property.SetMethod!.Name.Length;
                    var named = property.SetMethod!.Name.StartsWith("set_", StringComparison.Ordinal);
                    property.SetMethod?.IsPublic.Should().BeNull();
                    property.SetMethod?.Should().NotBeNull();
                    property.SetMethod?.Name.Should().NotBeNull();
                    property.SetMethod?.ReturnParameter.Should().BeNull();
                    property.SetMethod?.ReturnParameter?.Name.Should().NotBeNull();
                    var isSetter = property.SetMethod!.Name == "set_Id";
                    var isNotSetter = property.SetMethod?.Name != "set_Id";
                    var matches = property.SetMethod!.Name is "set_Id";
                    var sameParameter = property.SetMethod!.ReturnParameter == (object)property;
            """) + Assertions);

    [Fact]
    public Task SilentOnFetchingAMethodThatIsNotASetter() =>
        Silent("""typeof(Order).GetMethod("Reset")!.Invoke(order, null);""");

    [Fact]
    public Task SilentOnAnExpressionTreeAssigningAVariable() =>
        Silent(
            """
            var variable = Expression.Variable(typeof(int));
                    var assign = Expression.Assign(variable, Expression.Constant(7));
            """);

    [Fact]
    public Task SilentOnMakeBinaryBuildingAComparison() =>
        Silent(
            """
            var target = Expression.Parameter(typeof(Order));
                    var equal = Expression.MakeBinary(ExpressionType.Equal, Expression.Property(target, "Id"), Expression.Constant(7));
            """);

    [Fact]
    public Task SilentOnAnExpressionTreeCallingAMethodByName() =>
        Silent(
            """
            var target = Expression.Parameter(typeof(Order));
                    var call = Expression.Call(target, "Reset", null);
            """);

    [Fact]
    public Task SilentOnAnExpressionTreeAssignmentToAGenericVariable() =>
        Verify.Silent(
            """
            public static class Variables
            {
                public static BinaryExpression Write<T>(T variable, Expression value) where T : ParameterExpression =>
                    Expression.Assign(variable, value);
            }
            """ + Order);

    [Fact]
    public Task SilentOnEmittingAFieldLoad() =>
        Silent(
            """
            var il = new DynamicMethod("read", typeof(int), new[] { typeof(Order) }, typeof(Order)).GetILGenerator();
                    il.Emit(OpCodes.Ldfld, typeof(Order).GetField("_count", BindingFlags.NonPublic | BindingFlags.Instance)!);
            """);

    [Fact]
    public Task SilentOnAnUnsafeAccessorToAMethodThatIsNotASetter() =>
        Verify.Silent(
            """
            public static class OrderAccess
            {
                [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Reset")]
                public static extern void Reset(Order order);
            }
            """ + Order);

    [Fact]
    public Task SilentOnAnUnrelatedSetValueMethod() =>
        Verify.Silent(
            """
            public sealed class Settings
            {
                public void SetValue(object key, object value) { }
            }

            public class SettingsTests
            {
                public void Arrange(Settings settings) => settings.SetValue("retries", 3);
            }
            """);

    private const string PropertyWrite = """
        public class OrderFactory
        {
            public void Arrange(Order order) => {|#0:typeof(Order).GetProperty("Id")!.SetValue(order, 7)|};
        }
        """ + Order;

    private static readonly string UnmarkedPropertyWrite = PropertyWrite.Replace("{|#0:", "").Replace("|}", "");

    [Fact]
    public Task SilentOutsideATestProject() =>
        Verify.InAssembly("Acme.Billing", referencesXunit: false, UnmarkedPropertyWrite);

    [Fact]
    public Task FiresInAProjectThatReferencesATestFrameworkWhateverItsName() =>
        Verify.InAssembly("Acme.Billing", referencesXunit: true, PropertyWrite, Write("PropertyInfo.SetValue"));

    /// <summary>
    /// A builder or support library references no test framework, but its name makes it part of
    /// the tests, so a write the rule refuses in a test cannot move into the builder unwaived.
    /// </summary>
    [Theory]
    [InlineData("Acme.Billing.Tests")]
    [InlineData("Acme.IntegrationTest")]
    [InlineData("Acme.Testing")]
    [InlineData("Acme.TestHelpers")]
    [InlineData("Acme.TestSupport")]
    [InlineData("Test")]
    public Task FiresInAProjectWithATestNamedSegment(string assemblyName) =>
        Verify.InAssembly(assemblyName, referencesXunit: false, PropertyWrite, Write("PropertyInfo.SetValue"));

    [Theory]
    [InlineData("Acme.Testimonials")]
    [InlineData("Acme.Contest")]
    [InlineData("Acme.Latest")]
    [InlineData("Acme.tests")]
    public Task SilentInAProjectWhoseNameOnlyLooksLikeATestName(string assemblyName) =>
        Verify.InAssembly(assemblyName, referencesXunit: false, UnmarkedPropertyWrite);
}
