// Copyright © Erickson Lopez. MIT License.
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace EricksonLopez.Transaction.Analyzers;

/// <summary>
/// Enforces transaction safety by detecting and preventing direct manipulation of <c>DbConnection</c> and <c>DbTransaction</c>
/// instances managed by <c>ITransactionContext</c> or <c>IDeferredTransactionContext</c>.
/// </summary>
/// <remarks>
/// Analyzes <see cref="InvocationExpressionSyntax"/>, <see cref="UsingStatementSyntax"/>, and
/// <see cref="LocalDeclarationStatementSyntax"/> nodes across C# syntax trees and reports diagnostic
/// <c>ELT001</c> when consumer code attempts to open, close, commit, roll back, or dispose transaction-managed primitives directly.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConnectionManipulationAnalyzer : DiagnosticAnalyzer
{
    private enum ManagedResourceKind
    {
        None = 0,
        Connection = 1,
        Transaction = 2
    }

    /// <summary>
    /// Specifies the diagnostic identifier for connection and transaction manipulation violations.
    /// </summary>
    public const string DiagnosticId = "ELT001";

    private const string TargetNamespace = "EricksonLopez.Transaction";
    private const string TransactionContextName = "ITransactionContext";
    private const string DeferredTransactionContextName = "IDeferredTransactionContext";

    private static readonly LocalizableString Title = "Direct manipulation of context-managed DbConnection or DbTransaction";
    private static readonly LocalizableString MessageFormat = "Do not invoke '{0}' on a context-managed Connection or Transaction. This corrupts the transaction state machine.";
    private static readonly LocalizableString Description = "Avoid manipulating the physical connection or transaction lifecycle manually (Open, Close, Dispose, ChangeDatabase, BeginTransaction, Commit, Rollback) when managed by TransactionManager.";
    private const string Category = "Usage";

    private const string HelpLinkUri = "https://github.com/ericksonlopezf/dotnet-transaction/blob/main/docs/analyzers.md#elt001";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId, Title, MessageFormat, Category, DiagnosticSeverity.Error, isEnabledByDefault: true, description: Description, helpLinkUri: HelpLinkUri);

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(
            AnalyzeNode,
            SyntaxKind.InvocationExpression,
            SyntaxKind.UsingStatement,
            SyntaxKind.LocalDeclarationStatement);
    }

    private static void AnalyzeNode(SyntaxNodeAnalysisContext context)
    {
        switch (context.Node)
        {
            case InvocationExpressionSyntax invocation:
                AnalyzeInvocation(context, invocation);
                break;
            case UsingStatementSyntax usingStatement:
                AnalyzeUsingStatement(context, usingStatement);
                break;
            case LocalDeclarationStatementSyntax localDeclaration:
                AnalyzeLocalDeclaration(context, localDeclaration);
                break;
        }
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context, InvocationExpressionSyntax invocation)
    {
        string methodName;
        Location diagnosticLocation;
        ExpressionSyntax? receiverExpression;

        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            methodName = memberAccess.Name.Identifier.Text;
            if (!IsDangerousConnectionMethod(methodName) && !IsDangerousTransactionMethod(methodName))
            {
                return;
            }

            diagnosticLocation = memberAccess.Name.GetLocation();
            receiverExpression = memberAccess.Expression;
        }
        else if (invocation.Expression is MemberBindingExpressionSyntax memberBinding)
        {
            methodName = memberBinding.Name.Identifier.Text;
            if (!IsDangerousConnectionMethod(methodName) && !IsDangerousTransactionMethod(methodName))
            {
                return;
            }

            diagnosticLocation = memberBinding.Name.GetLocation();
            receiverExpression = invocation.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression;
        }
        else
        {
            return;
        }

        if (receiverExpression is null)
        {
            return;
        }

        ManagedResourceKind resourceKind = ClassifyManagedResource(receiverExpression, context.SemanticModel, depth: 0, context.CancellationToken);
        if ((resourceKind == ManagedResourceKind.Connection && IsDangerousConnectionMethod(methodName)) ||
            (resourceKind == ManagedResourceKind.Transaction && IsDangerousTransactionMethod(methodName)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, diagnosticLocation, methodName));
        }
    }

    private static void AnalyzeUsingStatement(SyntaxNodeAnalysisContext context, UsingStatementSyntax usingStatement)
    {
        string methodArg = usingStatement.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword) ? "DisposeAsync" : "Dispose";

        if (usingStatement.Expression is ExpressionSyntax targetExpr &&
            ClassifyManagedResource(targetExpr, context.SemanticModel, depth: 0, context.CancellationToken) != ManagedResourceKind.None)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, targetExpr.GetLocation(), methodArg));
            return;
        }

        if (usingStatement.Declaration is VariableDeclarationSyntax declaration)
        {
            foreach (VariableDeclaratorSyntax declarator in declaration.Variables)
            {
                if (declarator.Initializer?.Value is ExpressionSyntax initExpr &&
                    ClassifyManagedResource(initExpr, context.SemanticModel, depth: 0, context.CancellationToken) != ManagedResourceKind.None)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Rule, initExpr.GetLocation(), methodArg));
                }
            }
        }
    }

    private static void AnalyzeLocalDeclaration(SyntaxNodeAnalysisContext context, LocalDeclarationStatementSyntax localDeclaration)
    {
        if (!localDeclaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword))
        {
            return;
        }

        string methodArg = localDeclaration.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword) ? "DisposeAsync" : "Dispose";
        foreach (VariableDeclaratorSyntax declarator in localDeclaration.Declaration.Variables)
        {
            if (declarator.Initializer?.Value is ExpressionSyntax initExpr &&
                ClassifyManagedResource(initExpr, context.SemanticModel, depth: 0, context.CancellationToken) != ManagedResourceKind.None)
            {
                context.ReportDiagnostic(Diagnostic.Create(Rule, initExpr.GetLocation(), methodArg));
            }
        }
    }

    private static ManagedResourceKind ClassifyManagedResource(
        ExpressionSyntax expression,
        SemanticModel semanticModel,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth > 4)
        {
            return ManagedResourceKind.None;
        }

        ExpressionSyntax unwrapped = UnwrapExpression(expression);
        if (unwrapped is ConditionalAccessExpressionSyntax conditional)
        {
            return ClassifyManagedResource(conditional.WhenNotNull, semanticModel, depth + 1, cancellationToken);
        }

        ISymbol? symbol = semanticModel.GetSymbolInfo(unwrapped, cancellationToken).Symbol;
        if (symbol is IPropertySymbol propertySymbol)
        {
            return ClassifyProperty(propertySymbol);
        }

        if (symbol is ILocalSymbol localSymbol)
        {
            return ClassifyLocalAlias(localSymbol, unwrapped, semanticModel, depth + 1, cancellationToken);
        }

        return ManagedResourceKind.None;
    }

    private static ExpressionSyntax UnwrapExpression(ExpressionSyntax expression)
    {
        ExpressionSyntax current = expression;
        while (true)
        {
            if (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }
            else if (current is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                current = postfix.Operand;
            }
            else if (current is CastExpressionSyntax cast)
            {
                current = cast.Expression;
            }
            else if (current is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AsExpression))
            {
                current = binary.Left;
            }
            else
            {
                return current;
            }
        }
    }

    private static ManagedResourceKind ClassifyLocalAlias(
        ILocalSymbol localSymbol,
        ExpressionSyntax usageSite,
        SemanticModel semanticModel,
        int nextDepth,
        CancellationToken cancellationToken)
    {
        foreach (SyntaxReference syntaxRef in localSymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax(cancellationToken) is VariableDeclaratorSyntax { Initializer.Value: ExpressionSyntax initExpr })
            {
                ManagedResourceKind initKind = ClassifyManagedResource(initExpr, semanticModel, nextDepth, cancellationToken);
                if (initKind != ManagedResourceKind.None)
                {
                    return initKind;
                }
            }
        }

        BlockSyntax? enclosingBlock = usageSite.FirstAncestorOrSelf<BlockSyntax>();
        if (enclosingBlock is not null)
        {
            foreach (SyntaxNode descendant in enclosingBlock.DescendantNodes())
            {
                if (descendant is AssignmentExpressionSyntax assignment &&
                    assignment.SpanStart < usageSite.SpanStart &&
                    SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(assignment.Left, cancellationToken).Symbol, localSymbol))
                {
                    ManagedResourceKind assignedKind = ClassifyManagedResource(assignment.Right, semanticModel, nextDepth, cancellationToken);
                    if (assignedKind != ManagedResourceKind.None)
                    {
                        return assignedKind;
                    }
                }
            }
        }

        return ManagedResourceKind.None;
    }

    private static ManagedResourceKind ClassifyProperty(IPropertySymbol propertySymbol)
    {
        ManagedResourceKind candidate = propertySymbol.Name switch
        {
            "Connection" or "ActiveConnection" => ManagedResourceKind.Connection,
            "Transaction" or "ActiveTransaction" => ManagedResourceKind.Transaction,
            _ => ManagedResourceKind.None
        };

        if (candidate == ManagedResourceKind.None || !IsTransactionContextType(propertySymbol.ContainingType))
        {
            return ManagedResourceKind.None;
        }

        return candidate;
    }

    private static bool IsTransactionContextType(INamedTypeSymbol typeSymbol)
    {
        if (IsDirectTransactionContextInterface(typeSymbol))
        {
            return true;
        }

        foreach (INamedTypeSymbol implemented in typeSymbol.AllInterfaces)
        {
            if (IsDirectTransactionContextInterface(implemented))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDirectTransactionContextInterface(INamedTypeSymbol typeSymbol) =>
        (typeSymbol.Name == TransactionContextName || typeSymbol.Name == DeferredTransactionContextName) &&
        typeSymbol.ContainingNamespace?.ToDisplayString() == TargetNamespace;

    private static bool IsDangerousConnectionMethod(string methodName) =>
        methodName is "Close" or "CloseAsync" or "Open" or "OpenAsync" or "Dispose" or "DisposeAsync"
            or "ChangeDatabase" or "ChangeDatabaseAsync" or "BeginTransaction" or "BeginTransactionAsync";

    private static bool IsDangerousTransactionMethod(string methodName) =>
        methodName is "Commit" or "CommitAsync" or "Rollback" or "RollbackAsync" or "Dispose" or "DisposeAsync";
}
