using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ConditionEvaluatorEdgeTests
{
    private static ContentValue T(string s) => ContentValue.Text(s);
    private static ContentValue N(double d) => ContentValue.Number(d);
    private static ContentValue Empty => ContentValue.Empty;

    [Fact]
    public void ConditionSet_EmptyRowsTrueForAllFalseForAny()
    {
        Assert.True(new ConditionSet(ConditionMatch.All, []).Evaluate());
        Assert.False(new ConditionSet(ConditionMatch.Any, []).Evaluate());
    }

    [Theory]
    [InlineData("Hello", ConditionOperators.Is, "hello", true)]
    [InlineData("Hello", ConditionOperators.IsNot, "world", true)]
    [InlineData("Quick Brown Fox", ConditionOperators.Contains, "brown", true)]
    [InlineData("Quick Brown Fox", ConditionOperators.DoesNotContain, "cat", true)]
    [InlineData("Report.pdf", ConditionOperators.BeginsWith, "rep", true)]
    [InlineData("Report.pdf", ConditionOperators.EndsWith, ".PDF", true)]
    [InlineData("abc-123", ConditionOperators.Matches, @"^[a-z]+-\d+$", true)]
    [InlineData("abc-123", ConditionOperators.Matches, @"^\d+$", false)]
    public void Evaluate_TextOperatorsAreCaseInsensitive(string left, string op, string right, bool expected)
    {
        Assert.Equal(expected, ConditionEvaluator.Evaluate(T(left), op, T(right), Empty));
    }

    [Fact]
    public void Evaluate_HasValueAndHasNoValueHandleEmptyAndWhitespace()
    {
        Assert.False(ConditionEvaluator.Evaluate(Empty, ConditionOperators.HasValue, Empty, Empty));
        Assert.False(ConditionEvaluator.Evaluate(T("   "), ConditionOperators.HasValue, Empty, Empty));
        Assert.True(ConditionEvaluator.Evaluate(T("x"), ConditionOperators.HasValue, Empty, Empty));
        Assert.True(ConditionEvaluator.Evaluate(Empty, ConditionOperators.HasNoValue, Empty, Empty));
        Assert.True(ConditionEvaluator.Evaluate(T("  "), ConditionOperators.HasNoValue, Empty, Empty));
    }

    [Theory]
    [InlineData(10, ConditionOperators.Equals_, 10, true)]
    [InlineData(10, ConditionOperators.NotEquals, 11, true)]
    [InlineData(10, ConditionOperators.GreaterThan, 9, true)]
    [InlineData(10, ConditionOperators.GreaterOrEqual, 10, true)]
    [InlineData(10, ConditionOperators.LessThan, 11, true)]
    [InlineData(10, ConditionOperators.LessOrEqual, 10, true)]
    public void Evaluate_NumericOperatorsWork(double left, string op, double right, bool expected)
    {
        Assert.Equal(expected, ConditionEvaluator.Evaluate(N(left), op, N(right), Empty));
    }

    [Theory]
    [InlineData(5, 1, 10, true)]
    [InlineData(5, 10, 1, true)] // reversed bounds swapped automatically
    [InlineData(0, 1, 10, false)]
    [InlineData(11, 1, 10, false)]
    public void Evaluate_BetweenSwapsReversedBounds(double x, double lo, double hi, bool expected)
    {
        Assert.Equal(expected, ConditionEvaluator.Evaluate(N(x), ConditionOperators.Between, N(lo), N(hi)));
    }

    [Fact]
    public void Evaluate_InvalidRegexAndUnknownOperatorThrowActionException()
    {
        Assert.Throws<ActionException>(() => ConditionEvaluator.Evaluate(T("abc"), ConditionOperators.Matches, T("[unclosed"), Empty));
        Assert.Throws<ActionException>(() => ConditionEvaluator.Evaluate(T("a"), "no_such_op", T("b"), Empty));
    }

    [Fact]
    public void Evaluate_BooleanOperatorsWork()
    {
        Assert.True(ConditionEvaluator.Evaluate(ContentValue.Bool(true), ConditionOperators.IsTrue, Empty, Empty));
        Assert.True(ConditionEvaluator.Evaluate(ContentValue.Bool(false), ConditionOperators.IsFalse, Empty, Empty));
    }
}
