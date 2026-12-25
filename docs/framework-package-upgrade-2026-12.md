# Signed framework package alignment (December 2026)

Update only the existing framework package references, not the gateway's
authorization, disabled-by-default execution, storage schema or provider policy.

| Reference | New verified signed version |
|---|---|
| Niobium.Abstractions | 5.0.139 |
| Niobium.Database.StorageTable | 5.0.142 |
| Niobium.Platform.StorageTable | 5.0.142 |
| Niobium.Platform.Functions | 5.0.139 |

Release 5.0.139 is from [4ef05708](https://github.com/niobium-nz/Niobium/commit/4ef057081d193c517f72366eaa18cc9fcaa4ae59),
and 5.0.142 is from [59ca7757](https://github.com/niobium-nz/Niobium/commit/59ca77572d04ce58fc0ed1384420fce05dbbc494).
The signed public artifacts were independently verified against exact nuspec
source commit and repository signatures. Actual official-feed restore has no
package resolution or audit warnings and resolves StorageTable/Identity/
Platform.Identity 5.0.142, with Helper/Abstractions/Platform/Functions
5.0.139. No synthetic source package or redundant direct reference is used.

Local cloud evidence: entire Release solution build succeeded with zero errors
and 17 existing obsolete MCP WithProperty overload warnings (not introduced by
this package change). 181/181 server unit tests passed. The nine local storage/
composition integration cases were attempted using the assembly-owned fixture;
the small shared cloud executor terminated the process with exit 137 before
completion. No integration result is claimed. The exact feature workflow must
run all 11 actual local integration cases, including native MCP loopback
Functions host and Bicep compilation, coverage, TEST packaging/deployment and
read-only deployed checks. Preserve the normal review and delivery gates.
No real provider execution or customer agent was enabled.
