**claude-opus-5-5**, 3 tasks, run `probe-cc-2b3`

| Variant | Success | pass^1 | F1 | Success common | Success long-tail | Success multi-domain | Tool recall | Tool precision | Steps | Input tok | Cache read | Output tok | p50 s | p95 s | $/run | $/success |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 2b-cc-tool-search@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 100% | 5.0 | 82,605 | 77% | 710 | 10.4 | 15.9 | 0.1192 | 0.1192 |
| 3-router@cc | 100% | 100% | 1.00 | 100% | 100% | 100% | 100% | 100% | 6.7 | 99,712 | 85% | 1,030 | 16.8 | 29.8 | 0.0744 | 0.0744 |
