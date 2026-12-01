# Known Limitations and Open Verification

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

| Item | Disposition |
| --- | --- |
| Loan date search accepts ISO yyyy-MM-dd while table displays a friendly date | Developer accepted for later maintenance |
| Author gender text search uses substring matching (Male can match Female) | Developer accepted; use gender filter for exact selection |
| Manual installer script uses sibling Publish/Releases folders | Documented reference; reconcile source-relative or configurable paths before stable packaging |
| Factory reset and fresh initialization | Explicit success confirmation still pending |
| Fresh PC installation | Validate SQL Express named instance, service and Windows permissions; SSMS is optional |
| Installer signature | Unsigned; Windows may show trust warnings |
| Automatic backup | Owner-session checks only; not an unattended service |
| External images | Not contained in SQL database backups; protect separately |
| Direct SQL architecture | Trusted workstations only; SQL privileges bypass app-level role boundary |
| Institutional policies | Library approval needed for fines, retention and lending defaults |

No major academic module was found missing in the targeted RC1 review. Source review and reported tests are not a formal security certification. Do not label stable V1.0 published until actual release assets and tag exist.
