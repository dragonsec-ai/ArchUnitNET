namespace ArchUnitSharp.Testing;

using ArchUnitSharp.Common.Extraction;

/// <summary>
/// The fluent form of <see cref="RuleAssert"/>: end a rule with <c>.AssertPasses()</c> or
/// <c>.AssertFails()</c>. Both delegate to <see cref="RuleAssert"/>, so they behave the same under
/// every test framework and need no adapter or configuration.
/// </summary>
/// <remarks>
/// This type is stateless and safe for concurrent use.
/// </remarks>
public static class RuleAssertExtensions
{
    /// <summary>
    /// Asserts that <paramref name="rule"/> passes. Equivalent to <see cref="RuleAssert.Passes"/>.
    /// </summary>
    /// <param name="rule">The rule to assert on. Must not be <see langword="null"/>.</param>
    /// <param name="options">The options to check with; <see langword="null"/> means the defaults in <see cref="CheckOptions"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rule"/> is <see langword="null"/>.</exception>
    /// <exception cref="AssertionFailedException">The rule found violations.</exception>
    public static void AssertPasses(this ICheckable rule, CheckOptions? options = null) =>
        RuleAssert.Passes(rule, options);

    /// <summary>
    /// Asserts that <paramref name="rule"/> fails. Equivalent to <see cref="RuleAssert.Fails"/>.
    /// </summary>
    /// <param name="rule">The rule to assert on. Must not be <see langword="null"/>.</param>
    /// <param name="options">The options to check with; <see langword="null"/> means the defaults in <see cref="CheckOptions"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rule"/> is <see langword="null"/>.</exception>
    /// <exception cref="AssertionFailedException">The rule passed, but the assertion expected it to fail.</exception>
    public static void AssertFails(this ICheckable rule, CheckOptions? options = null) =>
        RuleAssert.Fails(rule, options);
}
