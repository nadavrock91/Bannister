Run `dotnet run --project Checks/ConsultJarvis/ConsultJarvis.Checks.csproj` from the repository root.

This dependency-free console check links the production shared session parser and editor privacy transform. It exercises the exact reported paste, formatting and encoding variants, preservation of legitimate JSON escapes, rejection of invalid/duplicate blocks, and failure diagnostics. It never initializes MAUI or opens app data. A failed check exits nonzero.

The exact supplied paste succeeds under the original parser, receiving `{` as its first character. The check also demonstrates the original byte-zero backslash error using a clipboard variant with an escaped opening brace. It does not claim to automate the OS clipboard or MAUI screen.
