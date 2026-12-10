# WeightedComplexity.Analyzers — CCX001

A Roslyn analyzer that measures **cognitive complexity the way SonarQube S3776
does**, but keeps counting the complexity of the private methods a method
calls. Splitting a 30-point method into three private 10-point helpers no
longer makes the warning go away.

```text
warning CCX001: 'Process' has a weighted cognitive complexity of 15.25
                (threshold 15): own 7 + ParseLine 3.5 (7 x0.5)
                + ApplyDiscounts 4.75 (9.5 x0.5)
```

## Why this analyzer exists

The goal is to make it easier to follow the **SOLID principles** while you
write code, not only when someone points them out in a review. The analyzer
pushes towards small classes that each have one job, depend on abstractions
and can be **unit tested** on their own.

SonarQube's complexity rule looks at one method at a time. The quick way to
silence it is to move part of the method into a private method of the same
class. The warning disappears, but the design didn't change: the class still
has the same responsibilities, the logic still runs as one unit, and the
private method still can't be tested without going through the public one.
The complexity was cut up, not reduced.

CCX001 keeps counting that moved code, so the quick fix no longer works. What
does lower the score is moving logic **out of the class**, and that is where
SOLID comes in:

* **Single Responsibility.** This is the principle the analyzer enforces
  most directly. A class that parses, validates, applies business rules and
  saves the result will score high, however many private helpers it uses.
  Giving each of those jobs its own class (a repository for data access, a
  service for business rules, separate classes for mapping and validation)
  lowers the score, and each class gets exactly one reason to change.
* **Dependency Inversion.** Calls to other classes are deliberately not
  counted. A method that delegates to injected services scores low, so the
  easiest way to satisfy the analyzer is to depend on small interfaces
  instead of doing the work inline. Those dependencies can be mocked, which
  is what makes the classes unit testable in isolation.
* **Interface Segregation.** Small, focused classes lead to small, focused
  interfaces. A consumer depends only on the service it actually needs, not
  on one large class that does everything.
* **Open/Closed.** Behaviour that lives in separate classes behind an
  interface can be extended by adding a new implementation, instead of
  adding another branch to a long method that is already hard to follow.

When a service coordinates many steps, a **facade** can orchestrate a few
focused services instead of doing all the work itself. The facade stays
simple and has one responsibility, coordination, while each service behind
it is small and easy to test.

The analyzer doesn't check the SOLID principles directly, and it doesn't
know or enforce any particular architecture: using service and repository
layers is not mandatory. It measures complexity in a way that makes the
SOLID route the easiest way to a low score: spreading logic over several
small classes instead of one large one, however you choose to organize those
classes.

## The formula

```text
Effective(m, d) = Own(m)
                + Σ callees c of m: Weight(d+1) · Share(c) · Effective(c, d+1)

Weight(d) = 1 − first_level_discount · discount_decay^(d−1)
          = 0.5, 0.75, 0.875, …   with the defaults (0.5, 0.5)

Share(c)  = 1 / (number of methods in the class that call c)
            only when divide_by_caller_count = true
```

* `Own(m)` is Sonar's cognitive complexity of the method body by itself:
  +1 (+nesting) for `if`, `?:`, `switch`, loops and `catch`; +1 for `else if`,
  `else`, `goto`, each sequence of `&&` / `||`, and recursion. Lambdas,
  anonymous methods and local functions increase nesting, and local functions
  are counted as part of their method.
* Depth is counted from the method being reported, so a helper's score
  doesn't depend on who calls it.
* Only methods **of the same class** are followed (partial classes count as
  one class; nested classes are separate). Calls and method groups
  (`xs.Select(Map)`) both count.
* Cycles (A → B → A) are cut. Direct recursion is already +1 in `Own`.

Example (in the tests): `A` (own 10) → `B` (own 12) → `C` (own 8)
→ seen from `A`: `B = 12 + 0.75·8 = 18`, `A = 10 + 0.5·18 = 19` → reported.
`B` is also checked on its own: `12 + 0.5·8 = 16` → reported too.

## Configuration (`.editorconfig` or `.globalconfig`)

```ini
[*.cs]
# none | suggestion | warning | error
dotnet_diagnostic.CCX001.severity = warning
# or for the whole category:
# dotnet_analyzer_diagnostic.category-WeightedComplexity.severity = warning

# SonarQube S3776 default; reported when > threshold
dotnet_analyzer_diagnostic.category-WeightedComplexity.threshold = 15
# direct helpers count (1 - 0.5) = 50 %
dotnet_analyzer_diagnostic.category-WeightedComplexity.first_level_discount = 0.5
# discount x0.5 per extra level -> 50 / 75 / 87.5 %; 1 = flat
dotnet_analyzer_diagnostic.category-WeightedComplexity.discount_decay = 0.5
# how deep calls are followed: a number, or "all" for every call in the class
dotnet_analyzer_diagnostic.category-WeightedComplexity.max_depth = 10
# a helper used by N methods counts 1/N for each of them
dotnet_analyzer_diagnostic.category-WeightedComplexity.divide_by_caller_count = true
# private | all  (which same-class methods are followed)
dotnet_analyzer_diagnostic.category-WeightedComplexity.callee_scope = private
# all | entry_points
dotnet_analyzer_diagnostic.category-WeightedComplexity.report_on = all
```

`all` (the default) checks every method, each with its own callees weighted
from depth 1. A helper that is too complex on its own is flagged, even when
its weighted share keeps its caller under the threshold. One problem can then
give two warnings: on the helper and on its caller.

`entry_points` only reports non-private methods and private methods that
nothing in the class calls. A called private helper only counts through its
caller, so a single complex helper can go unreported.

For a class split over several files (partial class), the options are read
from the first file that declares it.

## Using it

**In a solution (project reference):**

```xml
<ProjectReference Include="..\path\WeightedComplexity.Analyzers.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

**As a NuGet package:** run
`dotnet pack src/WeightedComplexity.Analyzers -c Release` and push the
`.nupkg` to your feed. Then add a `PackageReference` (in
`Directory.Build.props` to cover every project).

## Development tools

All command-line tools are local dotnet tools listed in `dotnet-tools.json`.
Install them once after cloning:

```powershell
dotnet tool restore
```

### Formatting (CSharpier)

The code is formatted with [CSharpier](https://csharpier.com). Settings are in
`.csharpierrc.json`.

```powershell
dotnet csharpier format .
dotnet csharpier check .
```

In VS Code, install the recommended CSharpier extension: C# and XML files are
then formatted on save.

A git **pre-commit hook** ([Husky.Net](https://alirezanet.github.io/Husky.Net/))
formats the staged C# and XML files with CSharpier and stages the result, so
every commit is formatted. The hooks are in `.husky`, and the task is in
`.husky/task-runner.json`. They are installed automatically on the first
`dotnet build`, or by hand with:

```powershell
dotnet husky install
```

Set the environment variable `HUSKY=0` to skip the install, for example on a
build server.

### SonarQube

`Directory.Build.props` adds the `SonarAnalyzer.CSharp` package to every
project, so Sonar's rules (including S3776, the original cognitive complexity
rule) run in every build and in the IDE.

To send an analysis to a SonarQube server, use the scanner tool. Replace the
project key, server URL and token with your own:

```powershell
dotnet sonarscanner begin /k:"WeightedComplexity" /d:sonar.host.url="https://sonarqube.example.com" /d:sonar.token="<token>"
dotnet build
dotnet sonarscanner end /d:sonar.token="<token>"
```

### Versioning (GitVersion)

The package version comes from the git history, using the GitHub Flow settings
in `GitVersion.yml`. `GitVersion.MsBuild` applies it to the analyzer project on
every build and `dotnet pack`. Tag a commit `v1.2.3` to release that version,
or put `+semver: major`, `minor` or `patch` in a commit message to bump it.

To see the calculated version:

```powershell
dotnet gitversion
```

### Self-analysis

The analyzer checks its own code. `Directory.Build.props` attaches CCX001,
built straight from source, to every project in the solution. A project can't
load itself as an analyzer while it is being compiled, so
`src/WeightedComplexity.Analyzers.SelfAnalysis` compiles the analyzer's source
a second time with CCX001 attached. A normal `dotnet build` of the solution
runs the check; nothing from that project is shipped.

The root `.editorconfig` sets `report_on = all` for the repository's own code,
so every method stays at or under the threshold.

### Dev container

`.devcontainer/devcontainer.json` opens the project in a container with the
.NET 10 SDK, restores the tools and packages, installs the git hooks and the
recommended VS Code extensions. In VS Code, run **Dev Containers: Reopen in Container**.

## Layout

* `src/WeightedComplexity.Analyzers/CognitiveComplexityWalker.cs`:
  Sonar-style own complexity and call collection
* `src/WeightedComplexity.Analyzers/WeightedCognitiveComplexityAnalyzer.cs`:
  collects each class's methods and call graph, reports the diagnostic
* `src/WeightedComplexity.Analyzers/WeightedComplexityCalculator.cs`:
  the weighting formula
* `src/WeightedComplexity.Analyzers/WeightedComplexityOptions.cs`:
  `.editorconfig` options
* `src/WeightedComplexity.Analyzers.SelfAnalysis`: runs CCX001 on the
  analyzer's own source
* `tests/`: xUnit tests (Sonar examples, weighting and options)
* `samples/Sample`: a sample class that CCX001 flags, with a full
  `.editorconfig`

## Known limits

* Own complexity is a reimplementation of the Sonar rules, so it can be off by
  a point in edge cases compared with the real SonarQube scanner. The pattern
  combinators `and` / `or` are not counted, and neither are `??` or `?.`.
* Calls to properties (getters with logic) are not followed, only methods.
* A helper called only from a cycle (A → B → A) counts both as a caller of B
  and as called by B for `divide_by_caller_count`.
