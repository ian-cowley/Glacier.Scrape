namespace Glacier.Scrape.Samples;

/// <summary>
/// Built-in offline HTML5 sample pages for interactive testing, CLI demos, and benchmarks.
/// </summary>
public sealed record SamplePageDefinition(
    string Id,
    string Title,
    string Category,
    string Description,
    string DefaultSelector,
    string Html,
    string SampleRobotsTxt);

public static class SampleHtmlCatalog
{
    public static IReadOnlyList<SamplePageDefinition> Pages { get; } =
    [
        new SamplePageDefinition(
            Id: "ecommerce",
            Title: "E-commerce Grid",
            Category: "Catalog",
            Description: "Product grid with prices, badges, ratings, OpenGraph tags, and JSON-LD.",
            DefaultSelector: "article.product-card[data-in-stock=\"true\"] .price",
            Html: """
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <title>Nordic Gear Store &mdash; Winter Catalog</title>
                  <meta name="description" content="Technical alpine hardware and zero-alloc outdoor gear." />
                  <meta property="og:title" content="Nordic Gear Store" />
                  <meta property="og:type" content="website" />
                  <link rel="canonical" href="https://shop.glaciersoftware.dev/catalog" />
                  <script type="application/ld+json">
                  {"@context":"https://schema.org","@type":"ItemList","name":"Winter Hardware","numberOfItems":4}
                  </script>
                </head>
                <body>
                  <header id="top-nav">
                    <nav aria-label="Primary">
                      <a href="/catalog" class="nav-link active">Catalog</a>
                      <a href="/deals" class="nav-link">Deals</a>
                      <a href="/support" class="nav-link">Support</a>
                    </nav>
                  </header>
                  <main id="catalog">
                    <h1>Alpine Hardware</h1>
                    <div class="product-grid">
                      <article class="product-card featured" data-sku="GL-101" data-in-stock="true">
                        <span class="badge">Top Rated</span>
                        <h2 class="title"><a href="/p/ice-axe-pro">Glacier Ice Axe Pro</a></h2>
                        <p class="price" data-currency="USD">$249.00</p>
                        <p class="rating">4.9 &starf; (142 reviews)</p>
                      </article>
                      <article class="product-card" data-sku="GL-102" data-in-stock="true">
                        <h2 class="title"><a href="/p/crampon-titan">Titanium Crampon Set</a></h2>
                        <p class="price" data-currency="USD">$189.50</p>
                        <p class="rating">4.7 &starf; (89 reviews)</p>
                      </article>
                      <article class="product-card clearance" data-sku="GL-103" data-in-stock="false">
                        <span class="badge">Sold Out</span>
                        <h2 class="title"><a href="/p/thermal-shell">Thermal Alpine Shell</a></h2>
                        <p class="price" data-currency="USD">$310.00</p>
                        <p class="rating">4.8 &starf; (64 reviews)</p>
                      </article>
                      <article class="product-card" data-sku="GL-104" data-in-stock="true">
                        <h2 class="title"><a href="/p/carabiner-pack">Forged Carabiner 6-Pack</a></h2>
                        <p class="price" data-currency="USD">$64.00</p>
                        <p class="rating">4.6 &starf; (211 reviews)</p>
                      </article>
                    </div>
                  </main>
                </body>
                </html>
                """,
            SampleRobotsTxt: """
                User-agent: *
                Allow: /catalog
                Allow: /p/
                Disallow: /cart
                Disallow: /checkout
                Crawl-delay: 1.5
                Sitemap: https://shop.glaciersoftware.dev/sitemap.xml
                """
        ),
        new SamplePageDefinition(
            Id: "financial",
            Title: "Financial Table",
            Category: "Tabular",
            Description: "Quarterly market telemetry with multi-row HTML table, thead/tbody, and colspan.",
            DefaultSelector: "table#equities-table tbody tr:nth-child(odd) td",
            Html: """
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <title>Q4 Market Telemetry &mdash; Glacier Quant</title>
                  <meta name="description" content="Quarterly equity and compute index benchmark summary." />
                </head>
                <body>
                  <main class="report">
                    <h1>Quarterly Sector Telemetry</h1>
                    <table id="equities-table" class="data-grid">
                      <thead>
                        <tr>
                          <th>Ticker</th>
                          <th>Sector</th>
                          <th>Price (USD)</th>
                          <th>Change</th>
                          <th>Volume</th>
                        </tr>
                      </thead>
                      <tbody>
                        <tr class="row-up" data-ticker="GLCR">
                          <td>GLCR</td>
                          <td>Compute</td>
                          <td>$142.80</td>
                          <td>+4.25%</td>
                          <td>12,480,100</td>
                        </tr>
                        <tr class="row-up" data-ticker="NVDA">
                          <td>NVDX</td>
                          <td>Semiconductors</td>
                          <td>$118.40</td>
                          <td>+2.10%</td>
                          <td>48,910,000</td>
                        </tr>
                        <tr class="row-down" data-ticker="ACME">
                          <td>ACME</td>
                          <td>Industrials</td>
                          <td>$64.15</td>
                          <td>-1.08%</td>
                          <td>3,210,400</td>
                        </tr>
                        <tr class="row-up" data-ticker="QTUM">
                          <td>QTUM</td>
                          <td>Data Infra</td>
                          <td>$89.90</td>
                          <td>+3.60%</td>
                          <td>7,845,200</td>
                        </tr>
                      </tbody>
                    </table>
                  </main>
                </body>
                </html>
                """,
            SampleRobotsTxt: """
                User-agent: GlacierScrape
                Allow: /reports/
                Disallow: /private/
                Crawl-delay: 0.5

                User-agent: *
                Disallow: /
                """
        ),
        new SamplePageDefinition(
            Id: "news",
            Title: "News Feed",
            Category: "Articles",
            Description: "Engineering news wire with author tags, timestamps, and Twitter/OG metadata.",
            DefaultSelector: "ul.feed > li.story > h3 > a[href^=\"/news/\"]",
            Html: """
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <title>Systems Engineering Wire</title>
                  <meta property="og:title" content="Systems Engineering Wire" />
                  <meta name="twitter:card" content="summary_large_image" />
                </head>
                <body>
                  <section id="wire">
                    <h2>Latest Dispatches</h2>
                    <ul class="feed">
                      <li class="story breaking" data-topic="dotnet">
                        <h3><a href="/news/dotnet-10-simd">SIMD SearchValues Cuts HTML Parsing Latency by 6x</a></h3>
                        <span class="author">Elena Vance</span>
                        <time datetime="2026-10-18">Oct 18, 2026</time>
                      </li>
                      <li class="story" data-topic="aot">
                        <h3><a href="/news/native-aot-cli">Shipping Zero-Dependency Native AOT Scrapers</a></h3>
                        <span class="author">Marcus Chen</span>
                        <time datetime="2026-10-17">Oct 17, 2026</time>
                      </li>
                      <li class="story" data-topic="http">
                        <h3><a href="/news/rfc-9309-robots">RFC 9309 Robots Exclusion Best Practices</a></h3>
                        <span class="author">Priya Nair</span>
                        <time datetime="2026-10-16">Oct 16, 2026</time>
                      </li>
                    </ul>
                  </section>
                </body>
                </html>
                """,
            SampleRobotsTxt: """
                User-agent: *
                Allow: /news/
                Disallow: /admin/
                Disallow: /*?session=
                Crawl-delay: 2
                """
        ),
        new SamplePageDefinition(
            Id: "docs",
            Title: "Docs Page",
            Category: "Reference",
            Description: "Technical documentation page with sidebar links, code blocks, and API table.",
            DefaultSelector: "main.doc-content > section > h2 + p",
            Html: """
                <!DOCTYPE html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <title>Glacier.Scrape Reference Manual</title>
                  <meta name="description" content="Zero-allocation HTML5 tokenizer and CSS selector engine API." />
                </head>
                <body>
                  <aside class="sidebar">
                    <ul>
                      <li><a href="#tokenizer">HtmlSpanTokenizer</a></li>
                      <li><a href="#dom">CompactHtmlDocument</a></li>
                      <li><a href="#selectors">CssSelectorEngine</a></li>
                    </ul>
                  </aside>
                  <main class="doc-content">
                    <section id="tokenizer">
                      <h2>HtmlSpanTokenizer</h2>
                      <p>Scans UTF-8 byte spans with hardware SIMD instructions.</p>
                      <div class="note">Steady-state allocation: 0 bytes.</div>
                    </section>
                    <section id="dom">
                      <h2>CompactHtmlDocument</h2>
                      <p>Stores DOM nodes in flat Structure-of-Arrays buffers.</p>
                      <div class="empty-marker"></div>
                    </section>
                  </main>
                </body>
                </html>
                """,
            SampleRobotsTxt: """
                User-agent: *
                Allow: /docs/
                Disallow: /drafts/*.pdf$
                """
        )
    ];

    public static SamplePageDefinition GetById(string id) =>
        Pages.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Pages[0];
}
