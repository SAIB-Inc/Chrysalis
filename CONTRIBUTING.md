# Contributing to Chrysalis

## Setup

You need Git and the .NET 11 SDK (`global.json` pins the version).

1. Fork the repository and clone your fork:
   ```bash
   git clone https://github.com/YOUR_USERNAME/Chrysalis.git
   cd Chrysalis
   git remote add upstream https://github.com/SAIB-Inc/Chrysalis.git
   ```
2. Restore and build:
   ```bash
   dotnet restore
   dotnet build
   ```
3. Create a branch from an up-to-date `main`, for example `feature/your-feature-name`.

## Tests

Every test project uses xUnit v3 on Microsoft Testing Platform, so use an IDE test explorer that supports it.

```bash
dotnet build -c Release -warnaserror -m:8
bash scripts/test.sh
```

`scripts/test.sh` runs the offline tests of the Release build, including the integration tests that need no node, and prints the folder that holds the results. To run part of the suite, pass a filter after `--`:

```bash
dotnet test --project src/Chrysalis.Codec.Test -c Release --no-build -- --filter "FullyQualifiedName~CborTests"
```

The tests that need a node are described in [src/Chrysalis.IntegrationTests](src/Chrysalis.IntegrationTests/README.md), together with `test/devnet/devnet.sh`, which starts the private network they run against.

## Code style

`.editorconfig` raises every Roslyn style rule to a warning and the build turns warnings into errors, so a style violation fails the build. Before you commit, fix what can be fixed automatically:

```bash
dotnet format Chrysalis.slnx
```

- File-scoped namespaces: `namespace Foo;`
- No unused usings, parameters, variables or private members.
- `/// <summary>` documentation on every public type and member, except in projects whose `.editorconfig` or `NoWarn` turns CS1591 off.
- Test classes are `public`, which xUnit requires.

## Commits and pull requests

Commit messages and pull request titles follow [Conventional Commits](https://www.conventionalcommits.org/): `<type>(<scope>): <description>`, for example `fix(codec): handle empty asset name in deserialization`. The scope is optional and names a package: `codec`, `codegen`, `network`, `tx`, `plutus`, `wallet` or `crypto`.

| Type | Use for |
|------|---------|
| `feat` | A new feature |
| `fix` | A bug fix |
| `docs` | Documentation changes |
| `style` | Formatting that changes no behaviour |
| `refactor` | Restructuring without a change of behaviour |
| `perf` | Performance improvements |
| `test` | Adding or updating tests |
| `build` | Build system or dependency changes |
| `ci` | CI configuration changes |
| `chore` | Other maintenance |

1. Push your branch to your fork and open a pull request against `main`.
2. Say what the change does and why, link related issues and say how you tested it. Add tests for new behaviour and update the documentation it touches.
3. CI must pass.
4. Answer review comments. A maintainer squash-merges the pull request; then delete your branch.

Code reaches `main` only through pull requests, and nobody force-pushes `main`.

## Releases

A maintainer releases by tagging `main`; the `release.yml` workflow builds, tests, packs and publishes the packages to NuGet. There is no version-bump commit and no release pull request: the published version is the tag, and `Directory.Build.props` stays at the `0.0.0-dev` placeholder.

All packages share one version. Alphas are `vX.Y.Z-alpha`, the next minor for a feature release and the next patch for a fix, never `-alpha.N`; betas are `vX.Y.Z-beta`; the stable release is the next minor after the last alpha, without a suffix.

Before a tag, bring the README's [Node Compatibility](README.md#node-compatibility) table, [docs/known-issues.md](docs/known-issues.md) and [docs/MIGRATION.md](docs/MIGRATION.md) up to date.

1. Merge the change through a pull request and wait for CI on `main`.
2. Read the devnet workflow's result for the commit you will tag, and tag only if it passed: it is the only run against a node, Ogmios and Kupo, and no required check, so the release does not wait for it. No workflow runs `BlockfrostPreprodParametersMatchCli`: run `scripts/integration/run.sh` against a Preprod node with `CHRYSALIS_BLOCKFROST_KEY_FILE` and `CHRYSALIS_BLOCKFROST_URL` set, as the [integration tests](src/Chrysalis.IntegrationTests/README.md) describe; blockfrost.io closes its Preprod on 30 December 2026, so from then on give the address of a compatible Preprod server. The Koios tests use answers written from Koios's schema, not read from a server.
3. From an up-to-date `main`, create the release with an empty body, because the workflow writes the notes and `--generate-notes` would add them twice. Leave out `--prerelease` only for a stable tag.
   ```bash
   gh release create vX.Y.Z-alpha --title "vX.Y.Z-alpha" --prerelease --notes ""
   ```
4. Watch the workflow. If a check fails nothing is published: delete the release and its tag (`gh release delete vX.Y.Z-alpha --cleanup-tag --yes`), fix the cause through a pull request and release again. If the NuGet push fails partway, re-run the failed jobs. Never re-tag a version that already has packages on NuGet.
