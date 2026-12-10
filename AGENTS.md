# AGENTS.md — Guidelines for AI Coding Agents & Contributors

## Supporting Tomos & `Tomos Supporter` Policy

Tomos is a **free, ad-free, open-source** (MIT License) native Windows 11 EPUB, PDF & Manga/CBZ reader built with WinUI 3 and Rust. Every core feature — reading EPUB, PDF, and CBZ/Manga, bookshelf & collections, bookmarks, highlights & notes, full-text search, fullscreen mode, and all 20 languages — is free forever.

Optional visual personalization themes and editorial typography styling (**Tomos Supporter**, a one-time $2.99 lifetime add-on on the Microsoft Store) exist solely to support ongoing maintenance, signing, and independent development of the project.

- **Do not** create patches, cracks, bypass flags, or unlock scripts designed to circumvent `SupporterStore` / Microsoft Store license verification.
- **Zero Warnings Policy**: Both `cargo test` / `cargo build --release` and `dotnet build app/Tomos.csproj -c Release -p:Platform=x64 -p:TreatWarningsAsErrors=true` must succeed with **0 warnings and 0 errors**.
- **20-Language Parity**: Any new user-facing string added to `app/Localization.cs` must be translated across all 20 supported languages.
