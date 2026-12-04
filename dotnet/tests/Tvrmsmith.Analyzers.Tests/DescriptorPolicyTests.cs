using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Tvrmsmith.Analyzers.Tests;

/// <summary>
/// Every rule after TVRM0008 is one of the blocking rules whose only exception is a lint-changed
/// waiver, so its descriptor must carry <see cref="WellKnownDiagnosticTags.NotConfigurable"/>.
/// Without the tag a severity entry, <c>NoWarn</c>, a rule set or a <c>#pragma</c> could switch
/// it off, and lint-changed would honour a <c>[SuppressMessage]</c> on it.
/// </summary>
/// <remarks>
/// TVRM0001 to TVRM0008 shipped configurable, and target repos may already configure them.
/// </remarks>
public class DescriptorPolicyTests
{
    private static readonly string[] Configurable =
    [
        "TVRM0001", "TVRM0002", "TVRM0003", "TVRM0004", "TVRM0005", "TVRM0006", "TVRM0007", "TVRM0008",
    ];

    [Fact]
    public void EveryRuleAfterTvrm0008IsNotConfigurableSoOnlyAWaiverExceptsIt()
    {
        var descriptors = typeof(Descriptors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(DiagnosticDescriptor))
            .Select(field => (DiagnosticDescriptor)field.GetValue(null)!)
            .ToList();

        var untagged = descriptors
            .Where(descriptor => !Configurable.Contains(descriptor.Id)
                && !descriptor.CustomTags.Contains(WellKnownDiagnosticTags.NotConfigurable))
            .Select(descriptor => descriptor.Id);

        Assert.NotEmpty(descriptors);
        Assert.Empty(untagged);
    }
}
