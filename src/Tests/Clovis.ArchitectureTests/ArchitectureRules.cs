using Clovis.Common.Domain;
using NetArchTest.Rules;
using System.Reflection;
using System.Xml.Linq;
using Xunit;
using FluentAssertions;

namespace Clovis.ArchitectureTests;

/// <summary>
/// Architecture governance tests ensuring clean layer separation and dependency rules.
/// Equivalent to Java's ArielArchitectureGovernanceTest.
/// </summary>
public sealed class ArchitectureRules
{
    private static readonly string[] SharedLibraries =
    [
        "Clovis.Common.Domain",
        "Clovis.Observability",
        "Clovis.Caching",
        "Clovis.Outbox"
    ];

    private static readonly string[] Services =
    [
        "Clovis.EdgeGateway",
        "Clovis.IngestionService",
        "Clovis.RiskEngine",
        "Clovis.LedgerService",
        "Clovis.StreamProcessor",
        "Clovis.QueryService",
        "Clovis.BatchProcessor"
    ];

    [Fact]
    public void SharedLibraries_ShouldNotReferenceServices()
    {
        // Shared libraries should not depend on services (no circular deps)
        var result = Types.InAssemblies(SharedLibraries.Select(Assembly.Load).ToArray())
            .ShouldNot()
            .HaveDependencyOnAny(Services)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"Shared libraries should not reference services. Violations: {string.Join(", ", result.FailingTypes?.Select(t => t.FullName) ?? [])}");
    }

    [Fact]
    public void Services_ShouldNotReferenceEachOtherDirectly()
    {
        // Services should communicate via HTTP/gRPC, not direct references
        foreach (var service in Services)
        {
            var assembly = Assembly.Load(service);
            var result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOnAny(Services.Where(s => s != service).ToArray())
                .GetResult();

            result.IsSuccessful.Should().BeTrue(
                $"Service {service} should not directly reference other services. Violations: {string.Join(", ", result.FailingTypes?.Select(t => t.FullName) ?? [])}");
        }
    }

    [Fact]
    public void Domain_ShouldNotHaveExternalDependencies()
    {
        // Domain should be pure - no infrastructure dependencies
        var domainAssembly = Assembly.Load("Clovis.Common.Domain");
        var result = Types.InAssembly(domainAssembly)
            .ShouldNot()
            .HaveDependencyOn("Microsoft.EntityFrameworkCore")
            .And()
            .ShouldNot()
            .HaveDependencyOn("StackExchange.Redis")
            .And()
            .ShouldNot()
            .HaveDependencyOn("Confluent.Kafka")
            .And()
            .ShouldNot()
            .HaveDependencyOn("MassTransit")
            .And()
            .ShouldNot()
            .HaveDependencyOn("Hangfire")
            .And()
            .ShouldNot()
            .HaveDependencyOn("Polly")
            .And()
            .ShouldNot()
            .HaveDependencyOn("OpenTelemetry")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Domain library should have no infrastructure dependencies. Violations: {string.Join(\", \", result.FailingTypes?.Select(t => t.FullName) ?? [])}");
    }

    [Fact]
    public void Controllers_ShouldBeInControllersNamespace()
    {
        foreach (var service in Services)
        {
            var assembly = Assembly.Load(service);
            var result = Types.InAssembly(assembly)
                .That()
                .ResideInNamespace($"{service}.Controllers")
                .Should()
                .HaveNameEndingWith("Controller")
                .GetResult();

            result.IsSuccessful.Should().BeTrue(
                $"All controllers in {service} should end with 'Controller'");
        }
    }

    [Fact]
    public void Domain_ShouldOnlyContainRecordsAndEnums()
    {
        var domainAssembly = Assembly.Load("Clovis.Common.Domain");
        var result = Types.InAssembly(domainAssembly)
            .Should()
            .BeRecords()
            .Or()
            .BeEnums()
            .Or()
            .BeInterfaces()
            .Or()
            .BeStaticClasses()
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Domain should only contain records, enums, interfaces, and static classes");
    }

    [Fact]
    public void Observability_ShouldNotReferenceServices()
    {
        var obsAssembly = Assembly.Load("Clovis.Observability");
        var result = Types.InAssembly(obsAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(Services)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Observability should not reference services");
    }

    [Fact]
    public void Caching_ShouldNotReferenceServices()
    {
        var cacheAssembly = Assembly.Load("Clovis.Caching");
        var result = Types.InAssembly(cacheAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(Services)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Caching should not reference services");
    }

    [Fact]
    public void Outbox_ShouldNotReferenceServices()
    {
        var outboxAssembly = Assembly.Load("Clovis.Outbox");
        var result = Types.InAssembly(outboxAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(Services)
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Outbox should not reference services");
    }

    [Fact]
    public void AllPublicTypes_ShouldHaveXmlDocumentation()
    {
        var assemblies = Services.Concat(SharedLibraries);
        var failures = new List<string>();

        foreach (var assemblyName in assemblies)
        {
            var assembly = Assembly.Load(assemblyName);
            var xmlDocPath = Path.Combine(Path.GetDirectoryName(assembly.Location)!,
                $"{assembly.GetName().Name}.xml");

            if (!File.Exists(xmlDocPath))
            {
                failures.Add($"{assemblyName}: XML documentation file not generated at {xmlDocPath}");
                continue;
            }

            var doc = XDocument.Load(xmlDocPath);
            var members = doc.Root?.Element("members")?.Elements("member") ?? Enumerable.Empty<XElement>();
            var documentedIds = members
                .Select(m => m.Attribute("name")?.Value ?? string.Empty)
                .ToHashSet(StringComparer.Ordinal);

            var publicTypes = Types.InAssembly(assembly)
                .That()
                .ArePublic()
                .GetTypes();

            foreach (var type in publicTypes)
            {
                var typeId = $"T:{type.FullName}";
                if (!documentedIds.Contains(typeId))
                {
                    failures.Add($"{assemblyName}: Public type '{type.FullName}' missing XML <summary>");
                    continue;
                }

                foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (member is PropertyInfo or MethodInfo or FieldInfo or EventInfo or ConstructorInfo)
                    {
                        var memberId = member switch
                        {
                            MethodInfo m => $"M:{m.DeclaringType!.FullName}.{m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.FullName))})",
                            PropertyInfo p => $"P:{p.DeclaringType!.FullName}.{p.Name}",
                            FieldInfo f => $"F:{f.DeclaringType!.FullName}.{f.Name}",
                            EventInfo e => $"E:{e.DeclaringType!.FullName}.{e.Name}",
                            ConstructorInfo c => $"M:{c.DeclaringType!.FullName}.#ctor({string.Join(",", c.GetParameters().Select(p => p.ParameterType.FullName))})",
                            _ => string.Empty
                        };
                        if (!string.IsNullOrEmpty(memberId) && !documentedIds.Contains(memberId))
                        {
                            failures.Add($"{assemblyName}: Public member '{member.Name}' of '{type.FullName}' missing XML <summary>");
                        }
                    }
                }
            }
        }

        failures.Should().BeEmpty(
            $"All public types and members in services and shared libraries must have XML documentation. Violations ({failures.Count}):{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [Fact]
    public void NoCircularDependencies_BetweenSharedLibraries()
    {
        var sharedAssemblies = SharedLibraries.Select(Assembly.Load).ToArray();
        
        for (int i = 0; i < sharedAssemblies.Length; i++)
        {
            for (int j = i + 1; j < sharedAssemblies.Length; j++)
            {
                var result = Types.InAssembly(sharedAssemblies[i])
                    .ShouldNot()
                    .HaveDependencyOn(sharedAssemblies[j].GetName().Name!)
                    .GetResult();

                result.IsSuccessful.Should().BeTrue(
                    $"{sharedAssemblies[i].GetName().Name} should not depend on {sharedAssemblies[j].GetName().Name}");

                result = Types.InAssembly(sharedAssemblies[j])
                    .ShouldNot()
                    .HaveDependencyOn(sharedAssemblies[i].GetName().Name!)
                    .GetResult();

                result.IsSuccessful.Should().BeTrue(
                    $"{sharedAssemblies[j].GetName().Name} should not depend on {sharedAssemblies[i].GetName().Name}");
            }
        }
    }
}