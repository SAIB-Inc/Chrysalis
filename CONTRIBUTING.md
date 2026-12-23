# Contributing to Chrysalis

Thank you for your interest in contributing to Chrysalis! This document provides guidelines and processes for contributing to the project.

## Table of Contents

- [Code of Conduct](#code-of-conduct)
- [Getting Started](#getting-started)
- [Development Workflow](#development-workflow)
- [Commit Conventions](#commit-conventions)
- [Pull Request Process](#pull-request-process)
- [Release Process](#release-process)

## Code of Conduct

Please be respectful and constructive in all interactions. We're building software for the Cardano community and value collaboration.

## Getting Started

### Prerequisites

- .NET 11.0 SDK
- Git

### Setup

1. Fork the repository
2. Clone your fork:
   ```bash
   git clone https://github.com/YOUR_USERNAME/Chrysalis.git
   cd Chrysalis
   ```
3. Add upstream remote:
   ```bash
   git remote add upstream https://github.com/SAIB-Inc/Chrysalis.git
   ```
4. Restore and build:
   ```bash
   dotnet restore
   dotnet build
   ```

## Development Workflow

1. Create a feature branch from `main`:
   ```bash
   git checkout main
   git pull upstream main
   git checkout -b feature/your-feature-name
   ```

2. Make your changes and [run the offline tests](#tests).

3. Commit your changes following the [commit conventions](#commit-conventions)

4. Push to your fork and create a Pull Request

### Tests

Every test project uses xUnit v3 on Microsoft Testing Platform (MTP). Use
an MTP-capable IDE test explorer; the VSTest adapter is no longer included.

```bash
dotnet build -c Release -warnaserror -m:8
bash scripts/test.sh
```

The script skips the integration tests that need a node and prints a fresh results folder. Set
`results` to the printed folder (for example, `results=out/test-results.ABC123`).
Run `python3 scripts/test-manifest.py "$results" > "$results/manifest.txt"`,
then `diff -u before.txt after.txt` to compare names and outcomes on the same OS.
For a focused run, pass the filter after `--`, for example:
`dotnet test --project src/Chrysalis.Codec.Test -c Release --no-build -- --filter "FullyQualifiedName~CborTests"`.
Use `--report-xunit-trx` to write a TRX report and `--timeout` to limit the whole run.
For coverage on projects referencing `coverlet.MTP`, pass `-- --coverlet` (or
add `--coverlet` after an existing `--`). Plain `dotnet test` also includes integration tests.

### Code Quality

`.editorconfig` raises every Roslyn style rule to a warning and `Directory.Build.props` turns warnings
into errors (`EnforceCodeStyleInBuild`, `TreatWarningsAsErrors`; `GenerateDocumentationFile` enables CS1591), so a style violation fails the build.
Before committing, fix style violations automatically:

```bash
dotnet format Chrysalis.slnx
```

- File-scoped namespaces: `namespace Foo;`
- No unused usings, parameters, variables or private members
- `/// <summary>` documentation on every public type and member, except in projects that set CS1591 to none in `.editorconfig` (most test projects, `Chrysalis.Plutus`, both CLIs, benchmarks) or in `NoWarn` (`Chrysalis.Codec`) or that generate no documentation file (`test/install-check`); `Chrysalis.IntegrationTests` and `Chrysalis.Tx.Providers.UtxoRpc.Test` are not exempt
- Test classes are `public` (xUnit requirement)

## Commit Conventions

We use [Conventional Commits](https://www.conventionalcommits.org/) for clear and consistent commit history.

### Format

```
<type>(<scope>): <description>

[optional body]

[optional footer]
```

### Types

| Type | Description |
|------|-------------|
| `feat` | A new feature |
| `fix` | A bug fix |
| `docs` | Documentation changes |
| `style` | Code style changes (formatting, semicolons, etc.) |
| `refactor` | Code refactoring without feature changes |
| `perf` | Performance improvements |
| `test` | Adding or updating tests |
| `build` | Changes to build system or dependencies |
| `ci` | CI/CD configuration changes |
| `chore` | Other maintenance tasks |

### Scopes

Common scopes for this project:

- `codec` - Chrysalis.Codec
- `codegen` - Chrysalis.Codec.CodeGen
- `network` - Chrysalis.Network
- `tx` - Chrysalis.Tx and its providers
- `plutus` - Chrysalis.Plutus
- `wallet` - Chrysalis.Wallet
- `crypto` - Chrysalis.Crypto
- `release` - Release-related changes

### Examples

```
feat(tx): add methods to retrieve UTXOs by payment key
fix(codec): handle empty asset name in deserialization
docs: update README with new examples
```

## Pull Request Process

1. **Create a descriptive PR title** following commit conventions
2. **Fill out the PR template** with:
   - Description of changes
   - Related issues
   - Testing performed
3. **Ensure CI passes** - all tests must pass
4. **Request review** from maintainers
5. **Address feedback** promptly
6. **Squash and merge** when approved
7. **Always delete the branch** after merging

### PR Requirements

- Code under the demuxer's reader role is internal and bounded, never awaits, and completes other callers' waits only through the thread pool

- All tests must pass
- Code must build without errors
- Follow existing code style and patterns
- Update documentation if needed
- Add tests for new functionality

## Release Process

> **IMPORTANT**: Code reaches `main` only through Pull Requests. A release is then cut by **pushing a version tag to `main`** — the `release.yml` workflow builds, tests, packs, and publishes to NuGet. There is **no version-bump commit and no separate release PR**.

### Version Scheme

We use one shared semantic version in the **`v2.x` series**:

- **Alpha**: Start at `v2.0.0-alpha`. Each later alpha takes its own rising `v2.Y.Z-alpha` number: the **next minor** for a feature release (patch reset to zero), the **next patch** for a fix. **`v2.0.0-alpha.N` is not used.**
- **Beta**: `v2.Y.Z-beta` - Feature complete, bug fixes only
- **Stable**: Take the **next minor after the last alpha**, without a suffix; for example, last alpha `v2.3.x-alpha` → stable `v2.4.0`.

### Step-by-Step Release Process

> **No version file to bump.** `Directory.Build.props` stays at the `0.0.0-dev` placeholder; the published version is taken from the tag (the release workflow packs with `-p:Version=<tag>`).

#### 1. Merge the change(s)

Get the feature/fix PR(s) reviewed, green on CI, and squash-merged into `main` (see the Pull Request Process above). There is no separate release branch or version-bump commit.

#### 2. Create the Git Tag / GitHub Release

From an up-to-date `main` (`git checkout main && git pull origin main`):

```bash
gh release create vX.Y.Z-alpha \
  --title "vX.Y.Z-alpha" \
  --prerelease \
  --notes ""
```

Use `v2.0.0-alpha` first. For each later alpha, take the **next minor for a feature release** or the **next patch for a fix**, not `v2.0.0-alpha.N`. The stable takes the **next minor after the last alpha**, without a suffix (for example, after `v2.3.x-alpha`, use `v2.4.0`). Omit `--prerelease` only for that stable tag; the workflow auto-marks any tag containing `-` as a pre-release.

Leave the body empty — the release workflow's `softprops/action-gh-release` step runs on the tag push and populates the release notes via GitHub's auto-changelog. Passing `--generate-notes` here would double the body because the workflow would then append a second copy.

The tag also triggers build, test, pack, and publish of all packages.

#### 3. Verify CI/CD

The tag starts the release workflow, which:
1. Runs the CI checks (`ci.yml`) on the tagged commit; if one fails, nothing is published
2. Builds with warnings as errors and packs the packages in the README's [Packages](README.md#packages) table
3. Pushes them to NuGet.org
4. Fills in the release notes

If a check fails, delete the release and its tag (`gh release delete vX.Y.Z-alpha --cleanup-tag --yes`), fix the cause through a pull request, and release again. If the NuGet push fails partway, re-run the failed jobs; never re-tag a version that already has packages on NuGet.

### Release Checklist

- [ ] Update [`docs/MANIFEST.md`](docs/MANIFEST.md) for this release and complete its pre-release checklist (matrix, node-pinned dependencies, local-package integration, performance/results evidence and known limitations); obtain the owner's word before any push or publication.
- [ ] Feature/fix PR(s) merged to `main`, CI green
- [ ] `main` pulled locally and up to date
- [ ] `gh release create vX.Y.Z[-alpha] --prerelease --notes ""` (empty notes — the workflow generates them; passing `--generate-notes` here would duplicate the body)
- [ ] Release marked as pre-release (auto for any tag containing `-`)
- [ ] Release workflow succeeded: build, test, pack, NuGet push
- [ ] NuGet packages visible on NuGet.org
- [ ] Release notes reviewed for accuracy

### Hotfix Releases

For urgent fixes:

1. Create a hotfix branch from `main`
2. Apply the fix
3. Create the next hotfix tag (increment patch version)
4. Follow the standard PR and release process

### What NOT to Do

- **Never push code directly to `main`** - Always use Pull Requests
- **Never force push to `main`** - This destroys history
- **Never hand-edit the published version** - it comes from the tag, not a file
- **Never tag `main` before the change PR(s) are merged and CI is green**

## Questions?

If you have questions about contributing, please open an issue or reach out to the maintainers.

---

Thank you for contributing to Chrysalis!
