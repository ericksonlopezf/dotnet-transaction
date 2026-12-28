// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using Xunit;

namespace EricksonLopez.Transaction.ArchitectureTests;

public sealed class TransactionArchitectureTests
{
    private static readonly Assembly AbstractionsAssembly = typeof(ITransaction).Assembly;
    private static readonly Assembly CoreAssembly = typeof(TransactionManager).Assembly;
    private static readonly Assembly DapperAssembly = typeof(Dapper.TransactionDapperExtensions).Assembly;
    private static readonly Assembly PostgreSqlAssembly = typeof(PostgreSql.PostgreSqlConnectionFactory).Assembly;
    private static readonly Assembly SqlServerAssembly = typeof(SqlServer.SqlServerConnectionFactory).Assembly;
    private static readonly Assembly MySqlAssembly = typeof(MySql.MySqlConnectionFactory).Assembly;
    private static readonly Assembly MariaDbAssembly = typeof(MariaDb.MariaDbConnectionFactory).Assembly;
    private static readonly Assembly OracleAssembly = typeof(Oracle.OracleConnectionFactory).Assembly;
    private static readonly Assembly SqliteAssembly = typeof(Sqlite.SqliteConnectionFactory).Assembly;
    private static readonly Assembly EntityFrameworkCoreAssembly = typeof(EntityFrameworkCore.DbContextTransactionExtensions).Assembly;
    private static readonly Assembly ResilienceAssembly = typeof(Resilience.PollyTransactionExtensions).Assembly;
    private static readonly Assembly ResultAssembly = typeof(Result.TransactionResultExtensions).Assembly;
    private static readonly Assembly MediatorAssembly = typeof(Mediator.TransactionPipelineBehavior<,>).Assembly;
    private static readonly Assembly TestingAssembly = typeof(Testing.FakeTransactionManager).Assembly;

    [Fact]
    public void Abstractions_ShouldNotDependOn_CoreOrAdapters()
    {
        string[] forbidden =
        [
            "EricksonLopez.Transaction.Internal",
            "EricksonLopez.Transaction.Dialects",
            "EricksonLopez.Transaction.Diagnostics",
            "EricksonLopez.Transaction.DependencyInjection",
            "EricksonLopez.Transaction.Dapper",
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "EricksonLopez.Transaction.EntityFrameworkCore",
            "EricksonLopez.Transaction.Resilience",
            "EricksonLopez.Transaction.Result",
            "EricksonLopez.Transaction.Mediator",
            "Dapper",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client",
            "Microsoft.Data.Sqlite"
        ];

        AssertHasNoForbiddenDependencies(AbstractionsAssembly, forbidden);
        AbstractionsAssembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain("EricksonLopez.Transaction");
    }

    [Fact]
    public void Core_ShouldNotDependOn_DapperOrDialects()
    {
        string[] forbidden =
        [
            "EricksonLopez.Transaction.Dapper",
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "EricksonLopez.Transaction.EntityFrameworkCore",
            "EricksonLopez.Transaction.Resilience",
            "EricksonLopez.Transaction.Result",
            "EricksonLopez.Transaction.Mediator",
            "Dapper",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client"
        ];

        AssertHasNoForbiddenDependencies(CoreAssembly, forbidden);
    }

    [Fact]
    public void Dapper_ShouldNotDependOn_Dialects()
    {
        string[] forbidden =
        [
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client"
        ];

        AssertHasNoForbiddenDependencies(DapperAssembly, forbidden);
    }

    [Fact]
    public void ResultIntegration_ShouldNotDependOn_DapperOrDialects()
    {
        string[] forbidden =
        [
            "EricksonLopez.Transaction.Dapper",
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "Dapper",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client"
        ];

        AssertHasNoForbiddenDependencies(ResultAssembly, forbidden);
    }

    [Fact]
    public void Providers_ShouldNotDependOn_OtherProviders()
    {
        Assembly[] providerAssemblies =
        [
            PostgreSqlAssembly,
            SqlServerAssembly,
            MySqlAssembly,
            MariaDbAssembly,
            OracleAssembly,
            SqliteAssembly
        ];

        string[] providerNamespaces =
        [
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite"
        ];

        for (int i = 0; i < providerAssemblies.Length; i++)
        {
            string[] forbidden = providerNamespaces.Where((_, idx) => idx != i).ToArray();
            AssertHasNoForbiddenDependencies(providerAssemblies[i], forbidden);
        }
    }

    [Fact]
    public void SatelliteExtensions_ShouldNotDependOn_ConcreteProvidersOrEachOther()
    {
        string[] forbiddenDriversAndProviders =
        [
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "Npgsql",
            "Microsoft.Data.SqlClient",
            "MySqlConnector",
            "Oracle.ManagedDataAccess",
            "Oracle.ManagedDataAccess.Client"
        ];

        AssertHasNoForbiddenDependencies(
            EntityFrameworkCoreAssembly,
            [.. forbiddenDriversAndProviders, "EricksonLopez.Transaction.Resilience", "EricksonLopez.Transaction.Mediator"]);
        AssertHasNoForbiddenDependencies(
            ResilienceAssembly,
            [.. forbiddenDriversAndProviders, "EricksonLopez.Transaction.EntityFrameworkCore", "EricksonLopez.Transaction.Mediator"]);
        AssertHasNoForbiddenDependencies(
            MediatorAssembly,
            [.. forbiddenDriversAndProviders, "EricksonLopez.Transaction.EntityFrameworkCore", "EricksonLopez.Transaction.Resilience"]);

        EntityFrameworkCoreAssembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain("EricksonLopez.Transaction");
        ResilienceAssembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain("EricksonLopez.Transaction");
        MediatorAssembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain("EricksonLopez.Transaction");
    }

    [Fact]
    public void Providers_ShouldNotDependOn_SatelliteExtensions()
    {
        Assembly[] providerAssemblies =
        [
            PostgreSqlAssembly,
            SqlServerAssembly,
            MySqlAssembly,
            MariaDbAssembly,
            OracleAssembly,
            SqliteAssembly
        ];

        string[] satelliteNamespaces =
        [
            "EricksonLopez.Transaction.Dapper",
            "EricksonLopez.Transaction.EntityFrameworkCore",
            "EricksonLopez.Transaction.Result",
            "EricksonLopez.Transaction.Mediator",
            "EricksonLopez.Transaction.Resilience",
            "EricksonLopez.Transaction.Testing"
        ];

        foreach (Assembly providerAssembly in providerAssemblies)
        {
            AssertHasNoForbiddenDependencies(providerAssembly, satelliteNamespaces);
        }
    }

    [Fact]
    public void Testing_ShouldOnlyDependOn_Abstractions()
    {
        string[] forbidden =
        [
            "EricksonLopez.Transaction.Internal",
            "EricksonLopez.Transaction.PostgreSql",
            "EricksonLopez.Transaction.SqlServer",
            "EricksonLopez.Transaction.MySql",
            "EricksonLopez.Transaction.MariaDb",
            "EricksonLopez.Transaction.Oracle",
            "EricksonLopez.Transaction.Sqlite",
            "EricksonLopez.Transaction.Dapper",
            "EricksonLopez.Transaction.EntityFrameworkCore",
            "EricksonLopez.Transaction.Result",
            "EricksonLopez.Transaction.Mediator",
            "EricksonLopez.Transaction.Resilience"
        ];

        AssertHasNoForbiddenDependencies(TestingAssembly, forbidden);
        TestingAssembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain("EricksonLopez.Transaction");
    }

    [Fact]
    public void AllAssemblies_ShouldHaveConsistentNamingAndCopyright()
    {
        AbstractionsAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Abstractions");
        CoreAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction");
        DapperAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Dapper");
        PostgreSqlAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.PostgreSql");
        SqlServerAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.SqlServer");
        MySqlAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.MySql");
        MariaDbAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.MariaDb");
        OracleAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Oracle");
        SqliteAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Sqlite");
        EntityFrameworkCoreAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.EntityFrameworkCore");
        ResilienceAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Resilience");
        ResultAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Result");
        MediatorAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Mediator");
        TestingAssembly.GetName().Name.Should().Be("EricksonLopez.Transaction.Testing");

        Assembly[] allAssemblies =
        [
            AbstractionsAssembly,
            CoreAssembly,
            DapperAssembly,
            PostgreSqlAssembly,
            SqlServerAssembly,
            MySqlAssembly,
            MariaDbAssembly,
            OracleAssembly,
            SqliteAssembly,
            EntityFrameworkCoreAssembly,
            ResilienceAssembly,
            ResultAssembly,
            MediatorAssembly,
            TestingAssembly
        ];

        foreach (Assembly assembly in allAssemblies)
        {
            string? copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright;
            copyright.Should().NotBeNullOrWhiteSpace();
            copyright.Should().Contain("Erickson Lopez").And.Contain("MIT License");
        }
    }

    [Fact]
    public void Abstractions_ShouldHaveZeroExternalNuGetRuntimeDependencies()
    {
        string[] referencedNames = AbstractionsAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        referencedNames.Should().NotContain(name =>
            name.StartsWith("EricksonLopez.", StringComparison.Ordinal) ||
            name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) ||
            name.StartsWith("OpenTelemetry", StringComparison.Ordinal) ||
            name.Equals("Dapper", StringComparison.Ordinal) ||
            name.StartsWith("Polly", StringComparison.Ordinal));
    }

    [Fact]
    public void AllSignedRuntimeAssemblies_ShouldCarryCanonicalStrongNamePublicKeyToken()
    {
        Assembly[] allAssemblies =
        [
            AbstractionsAssembly,
            CoreAssembly,
            DapperAssembly,
            PostgreSqlAssembly,
            SqlServerAssembly,
            MySqlAssembly,
            MariaDbAssembly,
            OracleAssembly,
            SqliteAssembly,
            EntityFrameworkCoreAssembly,
            ResilienceAssembly,
            ResultAssembly,
            MediatorAssembly,
            TestingAssembly
        ];

        byte[] expectedToken = AbstractionsAssembly.GetName().GetPublicKeyToken()!;
        expectedToken.Should().NotBeNullOrEmpty();

        foreach (Assembly assembly in allAssemblies)
        {
            assembly.GetName().GetPublicKeyToken().Should().Equal(expectedToken);
        }
    }

    private static void AssertHasNoForbiddenDependencies(Assembly assembly, IReadOnlyList<string> forbiddenDependencies)
    {
        HashSet<string> violations = new(StringComparer.Ordinal);
        string assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";

        foreach (AssemblyName referencedAssembly in assembly.GetReferencedAssemblies())
        {
            if (MatchesForbiddenPrefix(referencedAssembly.Name, forbiddenDependencies))
            {
                violations.Add($"{assemblyName} -> AssemblyReference:{referencedAssembly.Name}");
            }
        }

        InspectCustomAttributes(assembly.GetCustomAttributesData(), assemblyName, forbiddenDependencies, violations);

        const BindingFlags AllDeclared =
            BindingFlags.Public |
            BindingFlags.NonPublic |
            BindingFlags.Instance |
            BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        foreach (Type type in assembly.GetTypes())
        {
            string ownerName = type.FullName ?? type.Name;
            InspectCustomAttributes(type.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
            InspectTypeDependency(type.BaseType, ownerName, assembly, forbiddenDependencies, violations);

            if (type.IsGenericTypeDefinition)
            {
                foreach (Type genericParam in type.GetGenericArguments())
                {
                    foreach (Type constraint in genericParam.GetGenericParameterConstraints())
                    {
                        InspectTypeDependency(constraint, ownerName, assembly, forbiddenDependencies, violations);
                    }
                }
            }

            foreach (Type iface in type.GetInterfaces())
            {
                InspectTypeDependency(iface, ownerName, assembly, forbiddenDependencies, violations);
            }

            foreach (FieldInfo field in type.GetFields(AllDeclared))
            {
                InspectCustomAttributes(field.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                InspectTypeDependency(field.FieldType, ownerName, assembly, forbiddenDependencies, violations);
            }

            foreach (PropertyInfo property in type.GetProperties(AllDeclared))
            {
                InspectCustomAttributes(property.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                InspectTypeDependency(property.PropertyType, ownerName, assembly, forbiddenDependencies, violations);
            }

            foreach (EventInfo evt in type.GetEvents(AllDeclared))
            {
                InspectCustomAttributes(evt.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                InspectTypeDependency(evt.EventHandlerType, ownerName, assembly, forbiddenDependencies, violations);
            }

            foreach (MethodInfo method in type.GetMethods(AllDeclared))
            {
                InspectCustomAttributes(method.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                InspectTypeDependency(method.ReturnType, ownerName, assembly, forbiddenDependencies, violations);

                if (method.IsGenericMethodDefinition)
                {
                    foreach (Type genericParam in method.GetGenericArguments())
                    {
                        foreach (Type constraint in genericParam.GetGenericParameterConstraints())
                        {
                            InspectTypeDependency(constraint, ownerName, assembly, forbiddenDependencies, violations);
                        }
                    }
                }

                foreach (ParameterInfo parameter in method.GetParameters())
                {
                    InspectCustomAttributes(parameter.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                    InspectTypeDependency(parameter.ParameterType, ownerName, assembly, forbiddenDependencies, violations);
                }

                InspectMethodBodyLocals(method, ownerName, assembly, forbiddenDependencies, violations);
            }

            foreach (ConstructorInfo constructor in type.GetConstructors(AllDeclared))
            {
                InspectCustomAttributes(constructor.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);

                foreach (ParameterInfo parameter in constructor.GetParameters())
                {
                    InspectCustomAttributes(parameter.GetCustomAttributesData(), ownerName, forbiddenDependencies, violations);
                    InspectTypeDependency(parameter.ParameterType, ownerName, assembly, forbiddenDependencies, violations);
                }

                InspectMethodBodyLocals(constructor, ownerName, assembly, forbiddenDependencies, violations);
            }
        }

        violations.Should().BeEmpty(
            $"Assembly '{assemblyName}' must not depend on [{string.Join(", ", forbiddenDependencies)}]");
    }

    private static void InspectMethodBodyLocals(
        MethodBase method,
        string ownerName,
        Assembly ownerAssembly,
        IReadOnlyList<string> forbiddenDependencies,
        HashSet<string> violations)
    {
        MethodBody? body = method.GetMethodBody();
        if (body is null)
        {
            return;
        }

        foreach (LocalVariableInfo local in body.LocalVariables)
        {
            InspectTypeDependency(local.LocalType, ownerName, ownerAssembly, forbiddenDependencies, violations);
        }
    }

    private static void InspectCustomAttributes(
        IList<CustomAttributeData> attributes,
        string ownerName,
        IReadOnlyList<string> forbiddenDependencies,
        HashSet<string> violations)
    {
        foreach (CustomAttributeData attribute in attributes)
        {
            InspectTypeDependency(attribute.AttributeType, ownerName, null, forbiddenDependencies, violations);
        }
    }

    private static void InspectTypeDependency(
        Type? dependencyType,
        string ownerName,
        Assembly? ownerAssembly,
        IReadOnlyList<string> forbiddenDependencies,
        HashSet<string> violations)
    {
        if (dependencyType is null || dependencyType.IsGenericParameter)
        {
            return;
        }

        while (dependencyType.HasElementType)
        {
            dependencyType = dependencyType.GetElementType()!;
            if (dependencyType.IsGenericParameter)
            {
                return;
            }
        }

        if (dependencyType.IsGenericType)
        {
            foreach (Type genericArgument in dependencyType.GetGenericArguments())
            {
                InspectTypeDependency(genericArgument, ownerName, ownerAssembly, forbiddenDependencies, violations);
            }
        }

        bool namespaceForbidden = MatchesForbiddenPrefix(dependencyType.Namespace, forbiddenDependencies);
        bool assemblyForbidden = dependencyType.Assembly != ownerAssembly &&
                                 MatchesForbiddenPrefix(dependencyType.Assembly.GetName().Name, forbiddenDependencies);

        if (namespaceForbidden || assemblyForbidden)
        {
            violations.Add($"{ownerName} -> {dependencyType.FullName} ({dependencyType.Assembly.GetName().Name})");
        }
    }

    private static bool MatchesForbiddenPrefix(string? candidate, IReadOnlyList<string> forbiddenDependencies)
    {
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        for (int i = 0; i < forbiddenDependencies.Count; i++)
        {
            string forbidden = forbiddenDependencies[i];
            if (candidate.Equals(forbidden, StringComparison.OrdinalIgnoreCase) ||
                candidate.StartsWith(forbidden + ".", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
