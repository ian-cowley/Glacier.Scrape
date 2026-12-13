# Reference: `glacier-scrape` CLI Arguments

`glacier-scrape` compiles with Native AOT (`IsAotCompatible=true`) and accepts local files, `http(s)://` URLs, or `sample:<id>` inputs.

---

## Commands

| Command | Synopsis | Key Flags |
| :--- | :--- | :--- |
| `select` | `select <input> <selector>` | `--attr name`, `--html`, `--json`, `--jsonl`, `--limit n` |
| `table` | `table <input>` | `--selector css`, `--index n`, `--format csv\|json\|jsonl\|table` |
| `links` | `links <input>` | `--base url`, `--external-only`, `--format text\|json\|csv` |
| `crawl` | `crawl <seed-url>` | `--max-pages n`, `--max-depth n`, `--concurrency n`, `--delay-ms n`, `--user-agent ua`, `--same-host`, `--no-robots`, `--json` |
| `robots` | `robots <url-or-file>` | `--user-agent ua`, `--test-path /path` |
| `bench` | `bench` | `--iterations n`, `--size-kb n` |
| `run` | `run [config]` | `--config file.json`, `--input src`, `--item sel`, `--field name=sel[@attr]`, `--format json\|jsonl\|csv`, `--out file` |

---

## Built-In Offline Sample Inputs

| Token | Description |
| :--- | :--- |
| `sample:ecommerce` | Product grid with prices, badges, OpenGraph tags, and JSON-LD |
| `sample:financial` | Equity market table with `thead` and `tbody` rows |
| `sample:news` | Engineering article feed with author and timestamp elements |
| `sample:docs` | Technical documentation page with sidebar and empty marker |
