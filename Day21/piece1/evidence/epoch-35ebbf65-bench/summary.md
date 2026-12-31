### Perf mode (EF command logging off, no counters)

| Variant | Run | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | Failed | DB commands |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 482871 | 16095 | 2.02 | 6.28 | 13.40 | 466.61 | 0 | n/a |
| after-l1 | 2 | 476482 | 15881 | 2.12 | 6.37 | 12.17 | 486.04 | 0 | n/a |
| after-l1 | 3 | 438770 | 14624 | 2.59 | 6.75 | 12.68 | 565.26 | 0 | n/a |
| **after-l1** | **median of 3** | | **15881** | **2.12** | **6.37** | **12.68** | | **0** | |
| after-redis | 1 | 481260 | 16036 | 2.02 | 6.50 | 13.06 | 666.64 | 0 | n/a |
| after-redis | 2 | 427368 | 14244 | 2.59 | 6.96 | 13.20 | 688.45 | 0 | n/a |
| after-redis | 3 | 448288 | 14942 | 2.04 | 6.88 | 13.69 | 846.41 | 0 | n/a |
| **after-redis** | **median of 3** | | **14942** | **2.04** | **6.88** | **13.2** | | **0** | |

### Count mode (EF command logging on: throughput is lower than perf mode)

| Variant | Run | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | Failed | DB commands |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 475135 | 15835 | 2.07 | 6.30 | 12.80 | 471.11 | 0 | 30 |
| after-l1 | 2 | 440969 | 14698 | 2.57 | 6.70 | 11.94 | 515.70 | 0 | 30 |
| after-l1 | 3 | 452842 | 15094 | 2.21 | 6.57 | 12.95 | 477.90 | 0 | 30 |
| **after-l1** | **median of 3** | | **15094** | **2.21** | **6.57** | **12.8** | | **0** | |
| after-redis | 1 | 472457 | 15748 | 2.13 | 6.25 | 12.36 | 651.86 | 0 | 10 |
| after-redis | 2 | 427778 | 14258 | 2.64 | 6.85 | 12.23 | 739.99 | 0 | 10 |
| after-redis | 3 | 430675 | 14354 | 2.25 | 6.87 | 13.86 | 663.50 | 0 | 10 |
| **after-redis** | **median of 3** | | **14354** | **2.25** | **6.85** | **12.36** | | **0** | |

### Cache counters in count mode

| Variant | Run | l1 hits | l1 misses | l2 hits | l2 misses | factory executions | stampede joins | Redis keyspace hits/misses |
|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 474987 | 148 | 0 | 0 | 30 | 118 | n/a |
| after-l1 | 2 | 440819 | 150 | 0 | 0 | 30 | 120 | n/a |
| after-l1 | 3 | 452646 | 196 | 0 | 0 | 30 | 166 | n/a |
| after-redis | 1 | 472235 | 222 | 20 | 10 | 10 | 192 | 40/23 |
| after-redis | 2 | 427628 | 150 | 20 | 10 | 10 | 120 | 40/23 |
| after-redis | 3 | 430525 | 150 | 20 | 10 | 10 | 120 | 40/23 |

### Stampede, cold key (200 concurrent requests for one page, empty cache, fresh process)

| Variant | Run | Requests | p50 ms | max ms | Failed | DB commands | factory executions | stampede joins | l2 misses |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 200 | 443.46 | 460.79 | 0 | 1 | 1 | 199 | 0 |
| after-l1 | 2 | 200 | 586.88 | 602.58 | 0 | 1 | 1 | 199 | 0 |
| after-l1 | 3 | 200 | 483.94 | 496.94 | 0 | 1 | 1 | 199 | 0 |
| after-redis | 1 | 200 | 635.61 | 647.86 | 0 | 1 | 1 | 199 | 1 |
| after-redis | 2 | 200 | 724.28 | 738.93 | 0 | 1 | 1 | 199 | 1 |
| after-redis | 3 | 200 | 636.65 | 653.12 | 0 | 1 | 1 | 199 | 1 |
