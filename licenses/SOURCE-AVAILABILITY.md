# Dependency source availability

The distribution uses unmodified NuGet binaries of OpenMcdf 3.4.0 and WeCantSpell.Hunspell 7.0.1. Their upstream source archives are retained in the source notice tree and copied with binary notices:

| Component | Source archive in this directory | Exact upstream revision | Retained terms |
| --- | --- | --- | --- |
| OpenMcdf 3.4.0 | `supplements/OpenMcdf-3.4.0/source.zip` | https://github.com/openmcdf/openmcdf/tree/687fae7286167035a2a1f2c7ab39720679a187a5 | The package's MPL-2.0 text is in `supplements/OpenMcdf-3.4.0/License.txt`. |
| WeCantSpell.Hunspell 7.0.1 | `supplements/WeCantSpell.Hunspell-7.0.1/source.zip` | https://github.com/aarondandy/WeCantSpell.Hunspell/tree/ab5709d95b2d23541984d22baa0ab2d1e783582f | The upstream notice retains MPL-1.1/GPL-2.0-or-later/LGPL-2.1-or-later alternatives. Full MPL-1.1 text is retained as `MPL-1.1.txt`; original source and package notices are unchanged. |

The source packages are provided alongside the binaries for source access under their applicable terms. No modification of those upstream library sources is claimed. The NuGet binary versions and exact source revisions are recorded by the packages' own metadata, and archive hashes are in `manifest.json`. These terms concern the corresponding dependency files; they do not replace the Nawa source license or other dependencies' terms.

The same tree also retains the exact TextMateSharp 3.0.1 source archive and metadata of its 51 bundled grammar packages. The retained Microsoft notice catalog describes upstream grammar origins and includes other Microsoft source components; its inclusion does not mean Nawa ships the whole VS Code application. TinyMist's Typst grammar declares Apache-2.0, and other grammar declarations and separate Swift/Pascal notices remain available with the source records.

The copied MarkView Mermaid/SVG extensions are supplied as editable C# source projects in this standalone tree, with their original MIT attribution and local compatibility/sanitization changes documented separately. Noto, Inter and CSharpMath's bundled fonts retain their own font licenses and copyright records.
