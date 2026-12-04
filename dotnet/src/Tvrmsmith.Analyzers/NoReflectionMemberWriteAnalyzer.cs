using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tvrmsmith.Analyzers;

/// <summary>
/// TVRM0009 <c>no-reflection-member-write</c>: any reflection-based write to a property or field,
/// in a compilation <see cref="TestProjectRecognition"/> accepts as a test project.
/// </summary>
/// <remarks>
/// <para>
/// The rule is written against the concept, an API whose purpose is to write a member's value by
/// reflection, so every form binds to the reflection symbols rather than to a method name:
/// <c>SetValue</c> and <c>SetValueDirect</c> on <c>FieldInfo</c>, <c>PropertyInfo</c> and
/// <c>PropertyDescriptor</c>; a property setter fetched through <c>SetMethod</c>,
/// <c>GetSetMethod</c> or <c>Type.GetMethod("set_...")</c>; <c>Type.InvokeMember</c> with a write
/// flag, or with flags it cannot read as a constant; <c>FormatterServices.PopulateObjectMembers</c>;
/// an expression-tree assignment to a member, built by a factory such as <c>Expression.Assign</c>,
/// <c>MakeBinary</c> or <c>MakeUnary</c> or by rewriting a node with <c>Update</c>, and
/// <c>Expression.Bind</c>; a setter called by name through <c>Expression.Call</c>; <c>stfld</c> and <c>stsfld</c> emitted through <c>ILGenerator</c>; and
/// an <c>[UnsafeAccessor]</c> to a field or a property setter.
/// </para>
/// <para>
/// A fetched setter that is only inspected writes nothing, so it is left alone: compared with
/// null, by a constant null pattern, <c>==</c>, <c>!=</c> or a <c>Should().BeNull()</c> statement,
/// the test that a property is read-only; or read for its metadata, such as <c>IsPublic</c>, by a
/// member access or a property pattern. A write API taken as a delegate is reported where it is
/// taken, since the arguments that could show it to be a read are not known there.
/// </para>
/// <para>
/// Outside the concept by decision: <c>RuntimeHelpers.GetUninitializedObject</c> and non-public
/// <c>Activator.CreateInstance</c>, which construct and write no member;
/// <c>PropertyInfo.GetAccessors()</c>; <c>dynamic</c>; and third-party wrappers such as
/// <c>PrivateObject</c>. A repository's own helper over <c>SetValue</c> is reported where the
/// helper is written.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoReflectionMemberWriteAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableArray<string> MemberWriteFlags =
        ImmutableArray.Create("SetField", "SetProperty", "PutDispProperty", "PutRefDispProperty");

    private static readonly ImmutableArray<string> FieldStoreOpCodes = ImmutableArray.Create("Stfld", "Stsfld");

    private static readonly ImmutableArray<string> WritingAccessorKinds = ImmutableArray.Create("Field", "StaticField");

    private static readonly ImmutableArray<string> MethodAccessorKinds = ImmutableArray.Create("Method", "StaticMethod");

    private const string SetterPrefix = "set_";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Descriptors.NoReflectionMemberWrite);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!TestProjectRecognition.IsTestProject(start.Compilation))
            {
                return;
            }

            var symbols = new ReflectionSymbols(start.Compilation);
            start.RegisterOperationAction(
                operation => AnalyzeInvocation(operation, symbols), OperationKind.Invocation);
            start.RegisterOperationAction(
                operation => AnalyzeMethodReference(operation, symbols), OperationKind.MethodReference);
            start.RegisterOperationAction(
                operation => AnalyzePropertyReference(operation, symbols), OperationKind.PropertyReference);
            start.RegisterSymbolAction(symbol => AnalyzeMethod(symbol, symbols), SymbolKind.Method);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, ReflectionSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var api = MemberWriteApi(invocation.TargetMethod, invocation, symbols);
        if (api is not null)
        {
            Report(context, invocation, api);
        }
    }

    /// <summary>A write API taken as a delegate, such as <c>Action&lt;object?, object?&gt; set = prop.SetValue</c>.</summary>
    private static void AnalyzeMethodReference(OperationAnalysisContext context, ReflectionSymbols symbols)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        var api = MemberWriteApi(reference.Method, invocation: null, symbols);
        if (api is not null)
        {
            Report(context, reference, api);
        }
    }

    /// <summary>
    /// The write API <paramref name="method"/> is, or null. <paramref name="invocation"/> is null
    /// when the arguments are unknown, and an unknown argument cannot be shown to be a read.
    /// </summary>
    private static string? MemberWriteApi(
        IMethodSymbol method, IInvocationOperation? invocation, ReflectionSymbols symbols)
    {
        return method.Name switch
        {
            "SetValue" or "SetValueDirect" => ValueSetterOwner(method.ContainingType, symbols) is { } owner
                ? owner.Name + "." + method.Name
                : null,
            "GetSetMethod" when InheritsFrom(method.ContainingType, symbols.PropertyInfo)
                && !IsOnlyInspected(invocation, symbols) => "PropertyInfo.GetSetMethod",
            "GetMethod" when InheritsFrom(method.ContainingType, symbols.Type)
                && MayNameASetter(invocation) && !IsOnlyInspected(invocation, symbols) => "Type.GetMethod",
            "InvokeMember" when InheritsFrom(method.ContainingType, symbols.Type)
                && MayWriteAMember(invocation, symbols) => "Type.InvokeMember",
            "PopulateObjectMembers" when InheritsFrom(method.ContainingType, symbols.FormatterServices)
                => "FormatterServices.PopulateObjectMembers",
            "Bind" when InheritsFrom(method.ContainingType, symbols.Expression) => "Expression.Bind",
            "Call" when InheritsFrom(method.ContainingType, symbols.Expression)
                && MayCallASetterByName(method, invocation) => "Expression.Call",
            "Emit" when InheritsFrom(method.ContainingType, symbols.ILGenerator)
                && EmittedFieldStore(invocation, symbols) is { } emit => emit,
            _ when InheritsFrom(method.ContainingType, symbols.Expression)
                && MayBuildAMemberAssignment(method, invocation, symbols)
                => method.ContainingType.Name + "." + method.Name,
            _ => null,
        };
    }

    private static void AnalyzePropertyReference(OperationAnalysisContext context, ReflectionSymbols symbols)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (reference.Property.Name == "SetMethod"
            && InheritsFrom(reference.Property.ContainingType, symbols.PropertyInfo)
            && !IsOnlyInspected(reference, symbols))
        {
            Report(context, reference, "PropertyInfo.SetMethod");
        }
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context, ReflectionSymbols symbols)
    {
        if (symbols.UnsafeAccessorAttribute is null)
        {
            return;
        }

        var method = (IMethodSymbol)context.Symbol;
        foreach (var attribute in method.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, symbols.UnsafeAccessorAttribute)
                && AccessorWritesAMember(method, attribute)
                && attribute.ApplicationSyntaxReference is { } syntax
                && ChangedFileScope.Reports(context.Options, syntax.SyntaxTree))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptors.NoReflectionMemberWrite,
                    syntax.GetSyntax(context.CancellationToken).GetLocation(),
                    "UnsafeAccessor"));
            }
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation operation, string api)
    {
        if (ChangedFileScope.Reports(context.Options, operation.Syntax.SyntaxTree))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.NoReflectionMemberWrite, operation.Syntax.GetLocation(), api));
        }
    }

    private static INamedTypeSymbol? ValueSetterOwner(INamedTypeSymbol? type, ReflectionSymbols symbols) =>
        symbols.ValueSetterOwners.FirstOrDefault(owner => InheritsFrom(type, owner));

    private static bool MayNameASetter(IInvocationOperation? invocation) =>
        invocation is null
        || (invocation.Arguments.FirstOrDefault()?.Value.ConstantValue is { HasValue: true, Value: string name }
            && name.StartsWith(SetterPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether an <c>Expression.Call</c> overload that finds its method by name may name a property
    /// setter. A name with no constant value cannot be shown not to, so it counts. The match ignores
    /// case because <c>Expression.Call</c> finds its method by name that way.
    /// </summary>
    private static bool MayCallASetterByName(IMethodSymbol method, IInvocationOperation? invocation)
    {
        var methodName = method.Parameters.FirstOrDefault(parameter => parameter.Name == "methodName");
        if (methodName is null)
        {
            return false;
        }

        return invocation is null
            || Argument(invocation, methodName.Ordinal)?.ConstantValue is not { HasValue: true, Value: string name }
            || name.StartsWith(SetterPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the <c>invokeAttr</c> flags may ask for a write. Flags with no constant value
    /// cannot be shown to be a read, so they count.
    /// </summary>
    private static bool MayWriteAMember(IInvocationOperation? invocation, ReflectionSymbols symbols)
    {
        if (invocation is null)
        {
            return true;
        }

        var flags = invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == "invokeAttr");
        if (flags is null || symbols.BindingFlags is null)
        {
            return false;
        }

        if (flags.Value.ConstantValue is not { HasValue: true, Value: { } value })
        {
            return true;
        }

        var bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return symbols.BindingFlags.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => MemberWriteFlags.Contains(field.Name) && field.HasConstantValue)
            .Any(field => (bits & Convert.ToInt64(field.ConstantValue, CultureInfo.InvariantCulture)) != 0);
    }

    /// <summary>
    /// Whether an <c>Expression</c> method may build an assignment to a member: a factory named
    /// for an assignment, such as <c>Assign</c>, <c>AddAssign</c>, <c>PreIncrementAssign</c> or
    /// <c>AddAssignChecked</c>; <c>MakeBinary</c> and <c>MakeUnary</c> with a node type that may be
    /// one; or the <c>Update</c> of a binary or unary node, whose node type is not known here.
    /// </summary>
    private static bool MayBuildAMemberAssignment(
        IMethodSymbol method, IInvocationOperation? invocation, ReflectionSymbols symbols)
    {
        var targetOrdinal = method.Name switch
        {
            _ when IsAssignmentName(method.Name) && method.IsStatic => 0,
            "MakeBinary" or "MakeUnary" when method.IsStatic => 1,
            "Update" when SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.BinaryExpression)
                || SymbolEqualityComparer.Default.Equals(method.ContainingType, symbols.UnaryExpression) => 0,
            _ => -1,
        };
        if (targetOrdinal < 0)
        {
            return false;
        }

        if (invocation is null)
        {
            return true;
        }

        return (targetOrdinal == 0 || MayBeAnAssignmentNodeType(Argument(invocation, 0)))
            && Argument(invocation, targetOrdinal) is { } target
            && MayBeAMemberTarget(WithoutConversions(target).Type, symbols);
    }

    private static bool IsAssignmentName(string name) =>
        name.EndsWith("Assign", StringComparison.Ordinal) || name.EndsWith("AssignChecked", StringComparison.Ordinal);

    /// <summary>
    /// Whether an <c>ExpressionType</c> argument may name an assignment. One with no constant value
    /// cannot be shown not to, so it counts.
    /// </summary>
    private static bool MayBeAnAssignmentNodeType(IOperation? nodeType) =>
        nodeType?.ConstantValue is not { HasValue: true, Value: { } value }
        || EnumMemberName(nodeType.Type, value) is not { } name
        || IsAssignmentName(name);

    /// <summary>
    /// Whether a value of <paramref name="type"/> may be a member or an indexer, a
    /// <c>MemberExpression</c> or an <c>IndexExpression</c>: one statically, one held as a base type
    /// such as <c>Expression</c>, or a type parameter none of whose class constraints rules it out.
    /// An <c>IndexExpression</c> may also be an array element; it counts, since it cannot be told
    /// apart from an indexer here.
    /// </summary>
    private static bool MayBeAMemberTarget(ITypeSymbol? type, ReflectionSymbols symbols) => type switch
    {
        ITypeParameterSymbol parameter => parameter.ConstraintTypes
            .Where(constraint => constraint.TypeKind != TypeKind.Interface)
            .All(constraint => MayBeAMemberTarget(constraint, symbols)),
        INamedTypeSymbol named => symbols.MemberTargets.Any(
            target => InheritsFrom(named, target) || InheritsFrom(target, named)),
        _ => false,
    };

    private static IOperation? Argument(IInvocationOperation invocation, int ordinal) =>
        invocation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == ordinal)?.Value;

    /// <summary>
    /// The emit that stores a field, named with its opcode, or null when the opcode is known to
    /// store none.
    /// </summary>
    private static string? EmittedFieldStore(IInvocationOperation? invocation, ReflectionSymbols symbols)
    {
        if (invocation is null)
        {
            return "ILGenerator.Emit";
        }

        return invocation.Arguments.FirstOrDefault()?.Value is IFieldReferenceOperation opCode
            && SymbolEqualityComparer.Default.Equals(opCode.Field.ContainingType, symbols.OpCodes)
            && FieldStoreOpCodes.Contains(opCode.Field.Name)
                ? "ILGenerator.Emit(OpCodes." + opCode.Field.Name + ")"
                : null;
    }

    /// <summary>
    /// Whether an <c>[UnsafeAccessor]</c> reaches a field, or a method named as a property setter.
    /// The method's own name stands in when the attribute sets no <c>Name</c>. The match keeps case
    /// because the runtime binds an accessor's name exactly.
    /// </summary>
    private static bool AccessorWritesAMember(IMethodSymbol method, AttributeData attribute)
    {
        var kind = EnumMemberName(attribute.ConstructorArguments.FirstOrDefault());
        if (kind is null)
        {
            return false;
        }

        if (WritingAccessorKinds.Contains(kind))
        {
            return true;
        }

        var name = attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "Name").Value.Value as string
            ?? method.Name;
        return MethodAccessorKinds.Contains(kind) && name.StartsWith(SetterPrefix, StringComparison.Ordinal);
    }

    private static string? EnumMemberName(TypedConstant constant) => EnumMemberName(constant.Type, constant.Value);

    private static string? EnumMemberName(ITypeSymbol? type, object? value) =>
        type?.GetMembers()
            .OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, value))?
            .Name;

    /// <summary>
    /// Whether a fetched setter is only inspected, which writes nothing: tested for null by
    /// <c>== null</c>, <c>!= null</c> or a <c>Should().BeNull()</c> statement, the shape of a test
    /// that a property has no setter; compared by a built-in <c>==</c> or <c>!=</c>
    /// (<see cref="IsEqualityTest"/>); matched by a pattern that binds nothing, such as
    /// <c>is null</c> or <c>is { IsPublic: false }</c>; or read through <c>.</c> or <c>?.</c> for
    /// metadata that cannot lead back to it (<see cref="Classify"/>). Any form that keeps the
    /// setter, such as <c>is { } setter</c> or <c>Should().Subject</c>, is not. The same holds for
    /// each value a read is followed to.
    /// </summary>
    private static bool IsOnlyInspected(IOperation? fetch, ReflectionSymbols symbols)
    {
        if (fetch is null)
        {
            return false;
        }

        var parent = fetch.Parent;
        var child = fetch;
        while (parent is IConversionOperation { IsImplicit: true })
        {
            child = parent;
            parent = parent.Parent;
        }

        return parent switch
        {
            IIsPatternOperation test => BindsNothing(test.Pattern),
            IBinaryOperation binary => IsEqualityTest(binary, child),
            IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: "Should" } should } =>
                IsNullAssertionStatement(should),
            IPropertyReferenceOperation read => IsInspectingRead(read, read.Property, read.Type, symbols),
            IInvocationOperation call => !call.Arguments.Any(argument => MayReceiveAValue(argument, symbols))
                && IsInspectingRead(call, call.TargetMethod, call.Type, symbols),
            IConditionalAccessOperation access when ReferenceEquals(access.Operation, child) =>
                IsOnlyInspected(ConditionalInstance(access.WhenNotNull), symbols),
            IConditionalAccessOperation access => IsOnlyInspected(access, symbols),
            _ => false,
        };
    }

    /// <summary>
    /// Whether a pattern only tests its value. A designation anywhere in it, or a deconstruction,
    /// whose <c>Deconstruct</c> runs code of its own, hands a value on.
    /// </summary>
    private static bool BindsNothing(IPatternOperation pattern) =>
        pattern.DescendantsAndSelf().All(operation => operation switch
        {
            IDeclarationPatternOperation declaration => declaration.DeclaredSymbol is null,
            IRecursivePatternOperation recursive => recursive.DeclaredSymbol is null
                && recursive.DeconstructionSubpatterns.IsEmpty,
            IListPatternOperation list => list.DeclaredSymbol is null,
            _ => true,
        });

    private static bool IsInspectingRead(
        IOperation read, ISymbol member, ITypeSymbol? type, ReflectionSymbols symbols) =>
        Classify(member, type, symbols) switch
        {
            ReadResult.Metadata => true,
            ReadResult.Reflection => IsOnlyInspected(read, symbols),
            _ => false,
        };

    /// <summary>
    /// What reading <paramref name="member"/> of a fetched setter, or of a value followed from it,
    /// yields. A read keeps the setter when it runs it, through <c>Invoke</c>, or yields what can: a
    /// method, a delegate such as <c>CreateDelegate</c> returns, a method handle, a metadata token
    /// that <c>Module.ResolveMethod</c> turns back into the method, a value whose type is not known
    /// here, or a reference such as <c>Name.GetPinnableReference()</c> returns, from which unsafe
    /// code rebuilds the whole name. Only a flag, a number, an enum or a <see cref="System.Type"/>
    /// returned by value ends the trail. Any other value is followed to where it is used: a
    /// reflection object such as a
    /// <c>ParameterInfo</c>, whose <c>Member</c> is the setter; a name, which <c>GetMethod(name)</c>
    /// or <c>InvokeMember</c> turns back into the setter; and an array or a struct, which may hold
    /// either, such as the <c>char[]</c> of <c>Name.ToCharArray()</c>.
    /// </summary>
    private static ReadResult Classify(ISymbol member, ITypeSymbol? type, ReflectionSymbols symbols)
    {
        if (member.Name is "MetadataToken"
            || ReturnsByReference(member)
            || (member.Name == "Invoke" && InheritsFrom(member.ContainingType, symbols.MethodBase)))
        {
            return ReadResult.Setter;
        }

        return ClassifyType(type, symbols);
    }

    private static bool ReturnsByReference(ISymbol member) => member switch
    {
        IMethodSymbol method => method.RefKind != RefKind.None,
        IPropertySymbol property => property.RefKind != RefKind.None,
        _ => false,
    };

    private static ReadResult ClassifyType(ITypeSymbol? type, ReflectionSymbols symbols) => type switch
    {
        IArrayTypeSymbol => ReadResult.Reflection,
        INamedTypeSymbol { SpecialType: SpecialType.System_Object } => ReadResult.Setter,
        INamedTypeSymbol named when SymbolEqualityComparer.Default.Equals(named, symbols.RuntimeMethodHandle)
            || InheritsFrom(named, symbols.MethodBase)
            || InheritsFrom(named, symbols.Delegate) => ReadResult.Setter,
        INamedTypeSymbol named when IsScalar(named) || InheritsFrom(named, symbols.Type) => ReadResult.Metadata,
        INamedTypeSymbol => ReadResult.Reflection,
        _ => ReadResult.Setter,
    };

    /// <summary>
    /// Whether a value of <paramref name="type"/>, copied, holds nothing but itself: <c>void</c>, a
    /// <c>bool</c>, a <c>char</c>, a number or an enum.
    /// </summary>
    private static bool IsScalar(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Enum
        || (type.IsValueType && type.SpecialType != SpecialType.None && !type.IsGenericType);

    /// <summary>
    /// Whether a call on a value followed from a setter may copy that value into an argument, as
    /// <c>Name.CopyTo(0, buffer, 0, n)</c> or <c>GetParameters().CopyTo(array, 0)</c> do: a
    /// <c>ref</c> or <c>out</c> argument, or one that is neither a scalar, a <see cref="System.Type"/>
    /// nor an immutable <c>string</c>. A <c>params</c> array the compiler builds is out of reach.
    /// </summary>
    private static bool MayReceiveAValue(IArgumentOperation argument, ReflectionSymbols symbols) =>
        argument.ArgumentKind != ArgumentKind.ParamArray
        && argument.Parameter is { } parameter
        && (parameter.RefKind is RefKind.Ref or RefKind.Out
            || (parameter.Type.SpecialType != SpecialType.System_String
                && ClassifyType(parameter.Type, symbols) != ReadResult.Metadata));

    /// <summary>
    /// The placeholder for the value a <c>?.</c> tested, found by following the access chain on the
    /// right of it, through the receiver of an extension call, back to where it starts; or null
    /// when the chain holds a form not followed here.
    /// </summary>
    private static IOperation? ConditionalInstance(IOperation? operation) => operation switch
    {
        IConditionalAccessInstanceOperation instance => instance,
        IConditionalAccessOperation inner => ConditionalInstance(inner.Operation),
        IMemberReferenceOperation member => ConditionalInstance(member.Instance),
        IInvocationOperation { Instance: null, TargetMethod.IsExtensionMethod: true } call =>
            ConditionalInstance(Argument(call, 0)),
        IInvocationOperation call => ConditionalInstance(call.Instance),
        IConversionOperation conversion => ConditionalInstance(conversion.Operand),
        _ => null,
    };

    /// <summary>
    /// Whether <c>Should()</c> is asserted null or not null by a statement of its own. A <c>?.</c>
    /// chain the assertion ends, such as <c>SetMethod?.Name.Should().NotBeNull()</c>, is that
    /// statement when nothing uses the chain's value.
    /// </summary>
    private static bool IsNullAssertionStatement(IInvocationOperation should)
    {
        if (should.Parent is not IInvocationOperation { TargetMethod.Name: "BeNull" or "NotBeNull" } assertion
            || !ReferenceEquals(assertion.Instance, should))
        {
            return false;
        }

        IOperation statement = assertion;
        while (statement.Parent is IConditionalAccessOperation access && ReferenceEquals(access.WhenNotNull, statement))
        {
            statement = access;
        }

        return statement.Parent is IExpressionStatementOperation;
    }

    /// <summary>
    /// Whether <c>==</c> or <c>!=</c> only tests its operand: against <c>null</c>, or through a
    /// built-in equality such as a string's or a reference's, which yields a <c>bool</c>. A
    /// user-defined operator runs code that is handed the operand.
    /// </summary>
    private static bool IsEqualityTest(IBinaryOperation binary, IOperation operand)
    {
        if (binary.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
        {
            return false;
        }

        var other = ReferenceEquals(binary.LeftOperand, operand) ? binary.RightOperand : binary.LeftOperand;
        return binary.OperatorMethod is null || IsNullConstant(other);
    }

    private static bool IsNullConstant(IOperation operation) =>
        WithoutConversions(operation).ConstantValue is { HasValue: true, Value: null };

    /// <summary>
    /// The operation under its implicit built-in conversions. A user-defined conversion is kept,
    /// since its operator, not the operand, decides the value.
    /// </summary>
    private static IOperation WithoutConversions(IOperation operation)
    {
        while (operation is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false } conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    private static bool InheritsFrom(INamedTypeSymbol? type, INamedTypeSymbol? target)
    {
        if (target is null)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, target))
            {
                return true;
            }
        }

        return false;
    }

    private enum ReadResult
    {
        /// <summary>The setter, or a value that runs or recovers it.</summary>
        Setter,

        /// <summary>A value that cannot lead back to the setter.</summary>
        Metadata,

        /// <summary>A reflection object that may lead back to the setter, judged where it is used.</summary>
        Reflection,
    }

    /// <summary>
    /// The reflection types each form binds to, resolved once per compilation. A type the target
    /// framework lacks, such as <c>UnsafeAccessorAttribute</c> before .NET 8, resolves to null and
    /// its form never matches.
    /// </summary>
    private sealed class ReflectionSymbols
    {
        public ReflectionSymbols(Compilation compilation)
        {
            PropertyInfo = compilation.GetTypeByMetadataName("System.Reflection.PropertyInfo");
            MethodBase = compilation.GetTypeByMetadataName("System.Reflection.MethodBase");
            Delegate = compilation.GetTypeByMetadataName("System.Delegate");
            RuntimeMethodHandle = compilation.GetTypeByMetadataName("System.RuntimeMethodHandle");
            Type = compilation.GetTypeByMetadataName("System.Type");
            BindingFlags = compilation.GetTypeByMetadataName("System.Reflection.BindingFlags");
            FormatterServices = compilation.GetTypeByMetadataName("System.Runtime.Serialization.FormatterServices");
            Expression = compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression");
            MemberTargets = ImmutableArray.CreateRange(
                new[]
                {
                    compilation.GetTypeByMetadataName("System.Linq.Expressions.MemberExpression"),
                    compilation.GetTypeByMetadataName("System.Linq.Expressions.IndexExpression"),
                }.OfType<INamedTypeSymbol>());
            BinaryExpression = compilation.GetTypeByMetadataName("System.Linq.Expressions.BinaryExpression");
            UnaryExpression = compilation.GetTypeByMetadataName("System.Linq.Expressions.UnaryExpression");
            ILGenerator = compilation.GetTypeByMetadataName("System.Reflection.Emit.ILGenerator");
            OpCodes = compilation.GetTypeByMetadataName("System.Reflection.Emit.OpCodes");
            UnsafeAccessorAttribute =
                compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.UnsafeAccessorAttribute");
            ValueSetterOwners = ImmutableArray.CreateRange(
                new[]
                {
                    compilation.GetTypeByMetadataName("System.Reflection.FieldInfo"),
                    PropertyInfo,
                    compilation.GetTypeByMetadataName("System.ComponentModel.PropertyDescriptor"),
                }.OfType<INamedTypeSymbol>());
        }

        public INamedTypeSymbol? PropertyInfo { get; }

        public INamedTypeSymbol? MethodBase { get; }

        public INamedTypeSymbol? Delegate { get; }

        public INamedTypeSymbol? RuntimeMethodHandle { get; }

        public INamedTypeSymbol? Type { get; }

        public INamedTypeSymbol? BindingFlags { get; }

        public INamedTypeSymbol? FormatterServices { get; }

        public INamedTypeSymbol? Expression { get; }

        public ImmutableArray<INamedTypeSymbol> MemberTargets { get; }

        public INamedTypeSymbol? BinaryExpression { get; }

        public INamedTypeSymbol? UnaryExpression { get; }

        public INamedTypeSymbol? ILGenerator { get; }

        public INamedTypeSymbol? OpCodes { get; }

        public INamedTypeSymbol? UnsafeAccessorAttribute { get; }

        public ImmutableArray<INamedTypeSymbol> ValueSetterOwners { get; }
    }
}
