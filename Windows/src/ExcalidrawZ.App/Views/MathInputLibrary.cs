namespace ExcalidrawZ.App.Views;

internal sealed record MathTemplate(string Title, string Category, string Source);
internal sealed record MathSnippet(string Label, string Source);
internal sealed record MathSnippetSection(string Title, MathSnippet[] Snippets);

internal static class MathInputLibrary
{
    // Kept in step with macOS MathInputLibrary.swift; the runtimes are shared offline assets.
    public static readonly string[] FunctionColors = ["#6865db", "#e03131", "#2f9e44", "#f08c00", "#1971c2", "#9c36b5"];
    public static readonly MathSnippetSection[] Sections =
    [
        new("Structure", [new("a⁄b", @"\frac{a}{b}"), new("xⁿ", "x^{n}"), new("xₙ", "x_{n}"), new("√x", @"\sqrt{x}"), new("ⁿ√x", @"\sqrt[n]{x}"), new("( )", @"\left( x \right)")]),
        new("Operators", [new("±", @"\pm"), new("×", @"\times"), new("÷", @"\div"), new("·", @"\cdot"), new("≤", @"\le"), new("≥", @"\ge"), new("≠", @"\ne"), new("≈", @"\approx")]),
        new("Calculus", [new("∫", @"\int_a^b f(x)\,dx"), new("∑", @"\sum_{i=1}^{n} i"), new("∏", @"\prod_{i=1}^{n} i"), new("lim", @"\lim_{x \to 0} f(x)"), new("d⁄dx", @"\frac{d}{dx} f(x)"), new("∂⁄∂x", @"\frac{\partial}{\partial x} f(x, y)"), new("∞", @"\infty")]),
        new("Greek", [new("α", @"\alpha"), new("β", @"\beta"), new("γ", @"\gamma"), new("δ", @"\delta"), new("θ", @"\theta"), new("λ", @"\lambda"), new("π", @"\pi"), new("σ", @"\sigma"), new("ω", @"\omega"), new("Δ", @"\Delta"), new("Σ", @"\Sigma")]),
        new("Functions", [new("sin", @"\sin(x)"), new("cos", @"\cos(x)"), new("tan", @"\tan(x)"), new("log", @"\log(x)"), new("ln", @"\ln(x)")]),
        new("Layout", [new("cases", @"\begin{cases} a, & x > 0 \\ b, & x \le 0 \end{cases}"), new("matrix", @"\begin{bmatrix} a & b \\ c & d \end{bmatrix}"), new("→v", @"\vec{v}"), new("x̂", @"\hat{x}"), new("x̄", @"\bar{x}"), new("ẋ", @"\dot{x}")]),
    ];
    public static readonly MathTemplate[] Formulas =
    [
        new("Quadratic Formula", "Algebra", @"x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}"),
        new("Euler Identity", "Complex Numbers", @"e^{i\pi} + 1 = 0"),
        new("Binomial Theorem", "Algebra", @"(x + y)^n = \sum_{k=0}^{n} \binom{n}{k} x^{n-k} y^k"),
        new("Pythagorean Theorem", "Geometry", "a^2 + b^2 = c^2"),
        new("Slope Formula", "Coordinate Geometry", @"m = \frac{y_2 - y_1}{x_2 - x_1}"),
        new("Distance Formula", "Coordinate Geometry", @"d = \sqrt{(x_2 - x_1)^2 + (y_2 - y_1)^2}"),
        new("2x2 Matrix", "Linear Algebra", @"\begin{bmatrix} a & b \\ c & d \end{bmatrix}"),
        new("Determinant", "Linear Algebra", @"\det(A) = ad - bc"),
        new("Cases", "Layout", @"f(x) = \begin{cases} x^2, & x \ge 0 \\ -x, & x < 0 \end{cases}"),
        new("Derivative", "Calculus", @"\frac{d}{dx} f(x) = \lim_{h \to 0} \frac{f(x+h)-f(x)}{h}"),
        new("Integral", "Calculus", @"\int_a^b f(x)\,dx = F(b) - F(a)"),
        new("Taylor Series", "Calculus", @"f(x) = \sum_{n=0}^{\infty} \frac{f^{(n)}(a)}{n!}(x-a)^n"),
        new("Bayes Theorem", "Probability", @"P(A \mid B) = \frac{P(B \mid A)P(A)}{P(B)}"),
        new("Normal Distribution", "Statistics", @"f(x) = \frac{1}{\sigma\sqrt{2\pi}} e^{-\frac{1}{2}\left(\frac{x-\mu}{\sigma}\right)^2}"),
        new("Vector Norm", "Linear Algebra", @"\lVert \vec{v} \rVert = \sqrt{v_1^2 + v_2^2 + \cdots + v_n^2}"),
        new("Gradient", "Vector Calculus", @"\nabla f = \left\langle \frac{\partial f}{\partial x}, \frac{\partial f}{\partial y}, \frac{\partial f}{\partial z} \right\rangle"),
    ];
    public static readonly MathTemplate[] Functions =
    [
        new("Sine Function", "Trigonometry", @"f(x) = \sin(x)"), new("Cosine Function", "Trigonometry", @"f(x) = \cos(x)"),
        new("Tangent Function", "Trigonometry", @"f(x) = \tan(x)"), new("Linear Function", "Algebra", "f(x) = 2x + 1"),
        new("Quadratic Function", "Algebra", "f(x) = x^2 - 3x + 2"), new("Cubic Function", "Algebra", "f(x) = 0.2x^3 - x"),
        new("Exponential Function", "Algebra", "f(x) = exp(0.5x)"), new("Logarithmic Function", "Algebra", "f(x) = log(x)"),
        new("Absolute Value", "Algebra", "f(x) = abs(x)"), new("Square Root", "Algebra", "f(x) = sqrt(x)"),
    ];
}
