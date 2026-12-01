# Known Limitations and Open Verification

Updated: December 1, 2026  
Source baseline: `5022b9f5036d30733b663418946d4e467ed73677`  
Published release: [`v1.0.0`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0) · Schema V28.

| Item | Disposition |
| --- | --- |
| Loan date search accepts ISO yyyy-MM-dd while table displays a friendly date | Developer accepted for later maintenance |
| Author gender text search uses substring matching (Male can match Female) | Developer accepted; use gender filter for exact selection |
| Manual installer paths | Configurable PublishDir and ReleaseDir; stable packaging completed |
| Factory reset and fresh initialization | Accepted in developer-reported final release checklist |
| Fresh PC installation | Developer reported final acceptance passed; SQL Express named instance, running service and appropriate permissions remain requirements; SSMS is optional |
| Installer signature | Unsigned; Windows may show trust warnings |
| Automatic backup | Owner-session checks only; not an unattended service |
| External images | Not contained in SQL database backups; protect separately |
| Direct SQL architecture | Trusted workstations only; SQL privileges bypass app-level role boundary |
| Institutional policies | Library approval needed for fines, retention and lending defaults |

No major academic module was found missing in the targeted RC1 review. Source review and reported tests are not a formal security certification. Stable V1.0 tag and uploaded assets are verified. Binary contents and individual manual results were not independently tested.
