# Privacy Policy — Tomos

**Last Updated:** December 2026  
**Project Repository:** https://github.com/mauneven/tomos

Tomos is a free, open-source, native Windows 11 EPUB, PDF, and manga/comic reader. Your privacy is a foundational design principle: **Tomos runs 100% locally on your PC with zero developer servers, zero network telemetry, zero analytics, zero tracking, and zero advertisements.**

---

## 1. Data We Do NOT Collect

The developers of Tomos **do not collect, transmit, store, sell, or share** any personal information, book files, reading history, highlights, notes, usage metrics, crash telemetry, IP addresses, or device identifiers.

All document parsing, library indexing, and rendering happen strictly offline on your local Windows PC.

## 2. Data Stored Locally on Your Device

To preserve your library, reading progress, bookmarks, and preferences, Tomos stores a minimal set of files **exclusively on your local Windows PC** under `%LOCALAPPDATA%\Tomos\`:

- **Library & Reading State**: Local SQLite index of book metadata, last-read page/chapter positions, bookmarks, highlights, annotations, collections, and local reading statistics.
- **App & Personalization Settings**: Your chosen interface language, paper/OLED theme, font family, typography spacing, and reading mode preferences.

## 3. Microsoft Store Optional Add-On

If you install Tomos from the Microsoft Store and optionally choose to support the project via the **Tomos Supporter** cosmetic add-on, purchase verification is handled directly by Microsoft through the standard Windows `Windows.Services.Store.StoreContext` API under Microsoft's Privacy Statement. Tomos receives only a local boolean entitlement status and never sees your payment details or personal identity.

## 4. Deleting Your Data

You have full control over all locally stored data at any time:

- Delete `%LOCALAPPDATA%\Tomos\` (or uninstall Tomos) to remove all local metadata, annotations, and preferences completely. Your original book files on disk are never deleted without your explicit action.

## 5. Children's Privacy

Tomos does not knowingly collect any personal data from anyone, including children under 13 (or the applicable age in your jurisdiction).

## 6. Changes & Contact

Because Tomos is open source, every change to this policy and the application source code is publicly auditable at:
- **Source Code:** https://github.com/mauneven/tomos
- **Questions / Support:** https://github.com/mauneven/tomos/issues
