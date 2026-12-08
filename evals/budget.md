# Budget log

Every run that calls the model is listed here, newest last. Runs start only with the owner's yes for the budget.

| Run | Date | Model | Variants | Tasks × trials | Input tok | Cache read tok | Output tok | Cost USD | Approved budget |
|---|---|---|---|---|---:|---:|---:|---:|---|
| pilot-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | 10 × 1 (30 runs) | 102,862 | 436,519 | 14,953 | 0.90 | owner, 2026-12-07, Opus via Claude Code on the subscription (no API) |
| pilot-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 0-all-tools@cc | 10 × 1 (10 runs) | 270,504 | 7,493,471 | 4,414 | 2.94 | owner, 2026-12-07, Opus via Claude Code on the subscription (no API) |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | 76 × 1 (228 runs) | 663,323 | 3,407,956 | 113,450 | 6.27 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | part of trial 2 (125 runs; a batch stopped by hand, its runs relabelled from trial 1 to 2) | 323,179 | 1,780,846 | 51,232 | 3.00 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | 76 × 2 (103 runs) | 270,274 | 1,677,170 | 60,541 | 2.90 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | 76 × 4 (456 runs) | 1,166,327 | 6,966,078 | 224,158 | 11.70 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 1-curated@cc, 2a-search@cc, 4-code-mode@cc | 76 × 5 (228 runs) | 583,049 | 3,502,021 | 113,250 | 5.88 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 0-all-tools@cc | 76 × 1 (76 runs) | 1,175,735 | 58,227,088 | 33,376 | 18.19 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| full-cc-opus | 2026-12-07 | claude-opus-5-5 via Claude Code (subscription) | 0-all-tools@cc | 76 × 5 (304 runs) | 775,426 | 238,552,358 | 132,865 | 54.24 | owner, 2026-12-07, full matrix via Claude Code subscription in batches |
| probe-cc-2b3 | 2026-12-08 | claude-opus-5-5 via Claude Code (subscription) | 2b-cc-tool-search@cc, 3-router@cc | 3 × 1 (6 runs) | 76,506 | 470,445 | 5,222 | 0.58 | owner, 2026-12-08, probe of 2b/3 via Claude Code |
| probe-cc-2b3 (--ask) | 2026-12-08 | claude-opus-5-5 via Claude Code (subscription) | 2b-cc-tool-search@cc, 3-router@cc | 4 unscored questions (one 2b run with tool search off by mistake: 724K input; one 3 run hung, 0 tokens) | ~800,000 | ~540,000 | ~2,500 | ~2.30 | owner, 2026-12-08, probe of 2b/3 via Claude Code |
| full-cc-opus | 2026-12-08 | claude-opus-5-5 via Claude Code (subscription) | 2b-cc-tool-search@cc, 3-router@cc | 76 × 2 (182 runs) | 2,551,212 | 13,308,517 | 140,438 | 18.22 | owner, 2026-12-08, full 2b/3 via Claude Code subscription after the 13:00 reset |
