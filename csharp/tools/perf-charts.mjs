// 性能图表生成器：读取 built/perf-rXX/report-data.json，输出 docs/charts/rXX 的 SVG 与 index.html。
// 用法：node csharp/tools/perf-charts.mjs 114  或  node csharp/tools/perf-charts.mjs --all
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import path from "node:path";

const root = process.cwd();
const args = process.argv.slice(2);
const rounds = args.includes("--all") ? [107, 108, 109, 110, 111, 112, 113, 114] : args.length ? args.map(Number) : [114];

const W = 1280;
const FONT = "'Inter','Segoe UI','Microsoft YaHei',sans-serif";
const C = {
    ink: "#0f172a", body: "#334155", muted: "#64748b", faint: "#94a3b8",
    grid: "#e2e8f0", band: "#f8fafc", track: "#eef2f7", white: "#ffffff",
    blue: "#2563eb", blueSoft: "#93c5fd", cyan: "#0891b2", teal: "#0d9488",
    green: "#059669", amber: "#d97706", orange: "#ea580c", red: "#dc2626", violet: "#7c3aed", slate: "#64748b",
};
const groupColor = { start: "#2563eb", medium: "#d97706", tiny: "#0d9488", pr: "#7c3aed", other: "#64748b", excluded: "#cbd5e1" };
const groupLabel = { start: "启动", medium: "medium 族", tiny: "tiny-files 族", pr: "project-references", other: "其它", excluded: "不计入 geomean" };
const esc = s => String(s).replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
const num = (v, d = 2) => Number(v).toFixed(d);
const pct = (v, d = 2) => `${v >= 0 ? "+" : ""}${Number(v).toFixed(d)}%`;

const readData = r => {
    const file = path.join(root, `built/perf-r${r}/report-data.json`);
    return JSON.parse(readFileSync(file, "utf8"));
};

const groupOf = name => {
    if (["version", "empty-project", "small-first-diagnostic"].includes(name)) return "start";
    if (["tiny-files", "tiny-files-noemit", "tiny-files-noemit-on-error"].includes(name)) return "tiny";
    if (name === "tiny-files-incremental-edit") return "excluded";
    if (name === "huge-file" || name === "host-paths") return "other";
    if (name.startsWith("project-references-")) return "pr";
    return "medium";
};
const geomean = arr => Math.exp(arr.reduce((s, v) => s + Math.log(v), 0) / arr.length);

const svgDoc = (height, title, subtitle, body) => `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${W} ${height}" width="${W}" height="${height}" role="img" aria-label="${esc(title)}" font-family="${FONT}">
<style>
text{font-family:${FONT};font-variant-numeric:tabular-nums}
.title{font-size:22px;font-weight:700;fill:${C.ink};letter-spacing:-.2px}
.sub{font-size:12.5px;fill:${C.muted}}
.label{font-size:12px;fill:${C.body}}
.label-strong{font-size:12.5px;font-weight:600;fill:${C.ink}}
.value{font-size:12px;font-weight:700;fill:${C.ink}}
.small{font-size:10.5px;fill:${C.muted}}
.axis{font-size:11px;fill:${C.muted}}
</style>
<rect width="${W}" height="${height}" fill="${C.white}"/>
<text x="32" y="40" class="title">${esc(title)}</text>
${subtitle ? `<text x="32" y="62" class="sub">${esc(subtitle)}</text>` : ""}
${body}
</svg>
`;

function legendRow(items, x, y) {
    let out = "";
    let cx = x;
    for (const item of items) {
        out += `<rect x="${cx}" y="${y - 10}" width="11" height="11" rx="2.5" fill="${item.color}"/>`;
        out += `<text x="${cx + 17}" y="${y}" class="small" style="font-size:11.5px;fill:${C.body}">${esc(item.label)}</text>`;
        cx += 24 + String(item.label).length * 12.2;
    }
    return out;
}

function xAxisLine(plotX, y, plotW, ticks, xFor, labelY) {
    let out = `<line x1="${plotX}" y1="${y}" x2="${plotX + plotW}" y2="${y}" stroke="${C.grid}"/>`;
    for (const t of ticks) {
        const x = xFor(t);
        out += `<line x1="${x.toFixed(1)}" y1="${y}" x2="${x.toFixed(1)}" y2="${y + 5}" stroke="${C.faint}"/>`;
        out += `<text x="${x.toFixed(1)}" y="${labelY}" class="axis" text-anchor="middle">${esc(t)}</text>`;
    }
    return out;
}

function hbarRatio({ title, subtitle, rows, xMax, refLines = [], valueText, colorFn, legend = [], tooltip, sorted = false }) {
    const src = sorted ? [...rows].sort((a, b) => b.ratio - a.ratio) : rows;
    const labelX = 52, plotX = 330, plotW = 730, valueX = 1082, top = 96, rowH = 30;
    const bottom = 92;
    const height = top + src.length * rowH + bottom;
    const out = [];
    const xFor = v => plotX + (Math.min(v, xMax) / xMax) * plotW;
    const ticks = [0, 0.5, 1, 1.5, 2].filter(t => t <= xMax + 0.001);
    for (const t of ticks) {
        const x = xFor(t);
        out.push(`<line x1="${x.toFixed(1)}" y1="${top - 8}" x2="${x.toFixed(1)}" y2="${top + src.length * rowH + 2}" stroke="${t === 0 ? C.grid : "#eef2f7"}"/>`);
    }
    for (const line of refLines) {
        const x = xFor(line.value);
        out.push(`<line x1="${x.toFixed(1)}" y1="${top - 18}" x2="${x.toFixed(1)}" y2="${top + src.length * rowH + 2}" stroke="${line.color}" stroke-width="1.5" stroke-dasharray="${line.dash ?? "5 4"}"/>`);
        out.push(`<text x="${(x + 5).toFixed(1)}" y="${top - 20}" class="small" style="fill:${line.color};font-weight:600">${esc(line.label)}</text>`);
    }
    src.forEach((row, i) => {
        const y = top + i * rowH;
        const mid = y + rowH / 2;
        const ci = row.ci ? [Math.min(row.ci[0], row.ci[1]), Math.max(row.ci[0], row.ci[1])] : null;
        const tip = tooltip ? tooltip(row) : `${row.name}: ${row.ratio.toFixed(3)}`;
        out.push(`<g><title>${esc(tip)}</title>`);
        if (i % 2 === 0) out.push(`<rect x="20" y="${y + 1}" width="${W - 40}" height="${rowH - 2}" rx="5" fill="${C.band}"/>`);
        const gcol = groupColor[row.group] ?? C.slate;
        out.push(`<rect x="${labelX - 18}" y="${mid - 5}" width="4" height="10" rx="2" fill="${gcol}"/>`);
        const name = row.name + (row.group === "excluded" ? " *" : "");
        out.push(`<text x="${labelX}" y="${mid + 4}" class="label">${esc(name)}</text>`);
        out.push(`<rect x="${plotX}" y="${mid - 7}" width="${plotW}" height="14" rx="4" fill="${C.track}"/>`);
        const barW = Math.max(2, Math.min(row.ratio / xMax, 1) * plotW);
        const barColor = colorFn ? colorFn(row) : gcol;
        out.push(`<rect x="${plotX}" y="${mid - 7}" width="${barW.toFixed(1)}" height="14" rx="4" fill="${barColor}"/>`);
        if (ci) {
            const x1 = xFor(ci[0]), x2 = xFor(ci[1]);
            out.push(`<line x1="${x1.toFixed(1)}" y1="${mid}" x2="${x2.toFixed(1)}" y2="${mid}" stroke="${C.ink}" stroke-width="1.2" opacity=".55"/>`);
            out.push(`<line x1="${x1.toFixed(1)}" y1="${mid - 4}" x2="${x1.toFixed(1)}" y2="${mid + 4}" stroke="${C.ink}" stroke-width="1.2" opacity=".55"/>`);
            out.push(`<line x1="${x2.toFixed(1)}" y1="${mid - 4}" x2="${x2.toFixed(1)}" y2="${mid + 4}" stroke="${C.ink}" stroke-width="1.2" opacity=".55"/>`);
        }
        const vt = valueText ? valueText(row) : { main: row.ratio.toFixed(3), sub: ci ? `[${ci[0].toFixed(2)}, ${ci[1].toFixed(2)}]` : "" };
        out.push(`<text x="${valueX}" y="${mid + 4}" class="value" text-anchor="end">${esc(vt.main)}</text>`);
        if (vt.sub) out.push(`<text x="${valueX + 10}" y="${mid + 4}" class="small">${esc(vt.sub)}</text>`);
        out.push(`</g>`);
    });
    if (legend.length) out.push(legendRow(legend, plotX, height - 26));
    out.push(xAxisLine(plotX, top + src.length * rowH + 2, plotW, ticks, xFor, top + src.length * rowH + 22));
    const refNote = refLines.length ? `；参考线：${refLines.map(l => l.label).join("、")}` : "";
    out.push(`<text x="32" y="${height - 48}" class="small">横轴：相对基准比值${refNote}；竖线为 95% 配对 bootstrap 置信区间</text>`);
    return svgDoc(height, title, subtitle, out.join("\n"));
}

function hbarDual({ title, subtitle, rows, unit, colorA, colorB, labelA, labelB, ratioMode = "none", note = "" }) {
    const labelX = 52, plotX = 330, plotW = 610, valueColX = 1000, ratioColX = 1252, top = 96, rowH = 40;
    const maxVal = Math.max(...rows.map(r => Math.max(r.a, r.b))) * 1.06;
    const height = top + rows.length * rowH + 86;
    const out = [];
    const xFor = v => plotX + (v / maxVal) * plotW;
    const ticks = niceTicks(maxVal, 5);
    for (const t of ticks) {
        const x = xFor(t);
        out.push(`<line x1="${x.toFixed(1)}" y1="${top - 8}" x2="${x.toFixed(1)}" y2="${top + rows.length * rowH + 2}" stroke="${t === 0 ? C.grid : "#eef2f7"}"/>`);
    }
    out.push(legendRow([{ label: labelA, color: colorA }, { label: labelB, color: colorB }], plotX, 80));
    if (ratioMode !== "none") out.push(`<text x="${ratioColX}" y="80" class="small" text-anchor="end" style="font-weight:600">${ratioMode === "rss" ? "RSS 倍数" : "耗时比"}</text>`);
    rows.forEach((row, i) => {
        const y = top + i * rowH;
        if (i % 2 === 0) out.push(`<rect x="20" y="${y + 1}" width="${W - 40}" height="${rowH - 2}" rx="5" fill="${C.band}"/>`);
        const gcol = groupColor[row.group] ?? C.slate;
        out.push(`<g><title>${esc(`${row.name}: ${labelA} ${row.a.toFixed(2)} ${unit} / ${labelB} ${row.b.toFixed(2)} ${unit}`)}</title>`);
        out.push(`<rect x="${labelX - 18}" y="${y + 15}" width="4" height="10" rx="2" fill="${gcol}"/>`);
        out.push(`<text x="${labelX}" y="${y + 24}" class="label">${esc(row.name)}</text>`);
        const wa = Math.max(2, xFor(row.a) - plotX), wb = Math.max(2, xFor(row.b) - plotX);
        out.push(`<rect x="${plotX}" y="${y + 8}" width="${wa.toFixed(1)}" height="11" rx="3.5" fill="${colorA}"/>`);
        out.push(`<rect x="${plotX}" y="${y + 22}" width="${wb.toFixed(1)}" height="11" rx="3.5" fill="${colorB}"/>`);
        out.push(`<text x="${valueColX}" y="${y + 17}" class="small" text-anchor="end" style="fill:${colorA};font-weight:600">${row.a.toFixed(1)}</text>`);
        out.push(`<text x="${valueColX}" y="${y + 31}" class="small" text-anchor="end" style="fill:${colorB};font-weight:600">${row.b.toFixed(1)}</text>`);
        if (ratioMode === "rss") out.push(`<text x="${ratioColX}" y="${y + 24}" class="value" text-anchor="end" style="fill:${row.a / row.b >= 1.5 ? C.red : C.body}">${(row.a / row.b).toFixed(2)}×</text>`);
        if (ratioMode === "time") out.push(`<text x="${ratioColX}" y="${y + 24}" class="value" text-anchor="end" style="fill:${row.ratio >= 1 ? C.red : C.green}">${row.ratio.toFixed(3)}</text>`);
        out.push(`</g>`);
    });
    out.push(xAxisLine(plotX, top + rows.length * rowH + 2, plotW, ticks.map(t => `${t}`), xFor, top + rows.length * rowH + 22));
    out.push(`<text x="32" y="${height - 24}" class="small">单位：${esc(unit)}；${esc(note)}</text>`);
    return svgDoc(height, title, subtitle, out.join("\n"));
}

function niceTicks(maxVal, count) {
    const raw = maxVal / count;
    const mag = 10 ** Math.floor(Math.log10(raw));
    const norm = raw / mag;
    const step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10) * mag;
    const ticks = [];
    for (let v = 0; v <= maxVal + step * 0.001; v += step) ticks.push(Math.round(v * 1000) / 1000);
    return ticks;
}

function histChart({ title, subtitle, points, note }) {
    const left = 84, top = 110, plotW = 1130, plotH = 310, height = 520;
    const yMin = 1.0, yMax = 1.5;
    const yFor = v => top + plotH - ((v - yMin) / (yMax - yMin)) * plotH;
    const xFor = i => left + (points.length === 1 ? plotW / 2 : (i / (points.length - 1)) * plotW);
    const out = [];
    out.push(`<defs><linearGradient id="gArea" x1="0" y1="0" x2="0" y2="1"><stop offset="0%" stop-color="${C.blue}" stop-opacity=".18"/><stop offset="100%" stop-color="${C.blue}" stop-opacity="0"/></linearGradient></defs>`);
    for (let v = 1.0; v <= 1.5001; v += 0.1) {
        const y = yFor(v);
        out.push(`<line x1="${left}" y1="${y.toFixed(1)}" x2="${left + plotW}" y2="${y.toFixed(1)}" stroke="${C.grid}"/>`);
        out.push(`<text x="${left - 12}" y="${(y + 4).toFixed(1)}" class="axis" text-anchor="end">${v.toFixed(2)}</text>`);
    }
    const y15 = yFor(1.15);
    out.push(`<line x1="${left}" y1="${y15.toFixed(1)}" x2="${left + plotW}" y2="${y15.toFixed(1)}" stroke="${C.amber}" stroke-width="1.2" stroke-dasharray="4 5" opacity=".8"/>`);
    out.push(`<text x="${left + plotW}" y="${(y15 - 6).toFixed(1)}" class="small" text-anchor="end" style="fill:${C.amber}">1.15 表示层阈值</text>`);
    const y10 = yFor(1.0);
    out.push(`<line x1="${left}" y1="${y10.toFixed(1)}" x2="${left + plotW}" y2="${y10.toFixed(1)}" stroke="${C.green}" stroke-width="1.5" stroke-dasharray="6 5"/>`);
    out.push(`<text x="${left + plotW}" y="${(y10 - 6).toFixed(1)}" class="small" text-anchor="end" style="fill:${C.green};font-weight:600">1.0 追平</text>`);
    const linePts = points.map((p, i) => `${xFor(i).toFixed(1)},${yFor(p.value).toFixed(1)}`).join(" ");
    const area = `${left},${yFor(yMin).toFixed(1)} ${linePts} ${left + plotW},${yFor(yMin).toFixed(1)}`;
    out.push(`<polygon points="${area}" fill="url(#gArea)"/>`);
    out.push(`<polyline points="${linePts}" fill="none" stroke="${C.blue}" stroke-width="3" stroke-linejoin="round" stroke-linecap="round"/>`);
    points.forEach((p, i) => {
        const x = xFor(i), y = yFor(p.value), last = i === points.length - 1;
        out.push(`<g><title>${esc(`${p.label}: ${p.value.toFixed(4)}`)}</title>`);
        out.push(`<circle cx="${x.toFixed(1)}" cy="${y.toFixed(1)}" r="${last ? 6 : 4.5}" fill="${last ? C.blue : C.white}" stroke="${C.blue}" stroke-width="${last ? 2.5 : 2}"/>`);
        out.push(`<text x="${x.toFixed(1)}" y="${(y - 13).toFixed(1)}" class="small" text-anchor="middle" style="font-weight:${last ? 700 : 600};fill:${last ? C.blue : C.body}">${p.value.toFixed(4)}</text>`);
        out.push(`<text x="${x.toFixed(1)}" y="${top + plotH + 24}" class="axis" text-anchor="middle">${esc(p.label)}</text>`);
        out.push(`</g>`);
    });
    out.push(`<text x="32" y="${height - 28}" class="small">纵轴：21 项 geomean（本仓 ÷ tsrs，越低越好；排除 tiny-files-incremental-edit）。${esc(note)}</text>`);
    return svgDoc(height, title, subtitle, out.join("\n"));
}

function curveChart({ title, subtitle, curve, fixtures, note }) {
    const left = 84, top = 112, plotW = 1030, plotH = 330, height = 570;
    const base = curve[0];
    const colors = { medium: C.amber, "huge-file": C.red, declarations: C.violet };
    const idx = (row, f) => row.fixtures[f] / base.fixtures[f];
    const values = curve.flatMap(row => fixtures.map(f => idx(row, f) * 100));
    const rawMin = Math.min(...values), rawMax = Math.max(...values);
    const rawStep = Math.max(0.1, (rawMax - rawMin) / 6);
    const mag = 10 ** Math.floor(Math.log10(rawStep));
    const norm = rawStep / mag;
    const step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10) * mag;
    const pad = Math.max(step * 0.2, (rawMax - rawMin) * 0.04);
    const yMin = Math.floor((rawMin - pad) / step) * step;
    const yMax = Math.ceil((rawMax + pad) / step) * step;
    const xFor = i => left + (curve.length === 1 ? plotW / 2 : (i / (curve.length - 1)) * plotW);
    const yFor = v => top + plotH - ((v - yMin) / (yMax - yMin)) * plotH;
    const out = [];
    for (let v = yMin; v <= yMax + step * 1e-6; v += step) {
        const y = yFor(v);
        out.push(`<line x1="${left}" y1="${y.toFixed(1)}" x2="${left + plotW}" y2="${y.toFixed(1)}" stroke="${Math.abs(v - 100) < 0.001 ? C.faint : C.grid}" stroke-dasharray="${Math.abs(v - 100) < 0.001 ? "4 4" : "0"}"/>`);
        out.push(`<text x="${left - 12}" y="${(y + 4).toFixed(1)}" class="axis" text-anchor="end">${v.toFixed(1)}</text>`);
    }
    out.push(`<text x="${left - 12}" y="${top - 14}" class="axis" text-anchor="end" style="font-weight:600">%</text>`);
    const labels = curve.map((row, i) => {
        const raw = row.name.replace(/-final$/, "");
        if (raw.toLowerCase() === "final") return `r${i === 0 ? "" : ""}final`;
        return raw;
    });
    // 首项用 r{round}-final 或原名称，末项用 final
    labels[0] = curve[0].name;
    labels[labels.length - 1] = "final";
    curve.forEach((row, i) => {
        const x = xFor(i);
        out.push(`<line x1="${x.toFixed(1)}" y1="${top}" x2="${x.toFixed(1)}" y2="${top + plotH}" stroke="#f1f5f9"/>`);
        out.push(`<text x="${x.toFixed(1)}" y="${top + plotH + 24}" class="axis" text-anchor="middle" style="fill:${i === curve.length - 1 ? C.ink : C.muted};font-weight:${i === curve.length - 1 ? 700 : 400}">${esc(labels[i])}</text>`);
        if (i > 0) {
            const prev = curve[i - 1];
            const d = fixtures.map(f => (idx(row, f) - idx(prev, f)) * 100);
            out.push(`<text x="${x.toFixed(1)}" y="${top + plotH + 42}" class="small" text-anchor="middle" style="font-size:9.5px">${d.map(v => `${v >= 0 ? "+" : ""}${v.toFixed(1)}`).join(" / ")}</text>`);
        }
    });
    fixtures.forEach((f, fi) => {
        const col = colors[f] ?? [C.blue, C.teal, C.violet][fi % 3];
        const pts = curve.map((row, i) => `${xFor(i).toFixed(1)},${yFor(idx(row, f) * 100).toFixed(1)}`).join(" ");
        out.push(`<polyline points="${pts}" fill="none" stroke="${col}" stroke-width="3" stroke-linejoin="round" stroke-linecap="round"/>`);
        curve.forEach((row, i) => {
            const v = idx(row, f) * 100;
            out.push(`<g><title>${esc(`${labels[i]} ${f}: ${v.toFixed(2)}%（${row.fixtures[f].toLocaleString("en-US")} B）`)}</title>`);
            out.push(`<circle cx="${xFor(i).toFixed(1)}" cy="${yFor(v).toFixed(1)}" r="${i === curve.length - 1 ? 5 : 3.8}" fill="${C.white}" stroke="${col}" stroke-width="2.3"/>`);
            out.push(`</g>`);
        });
    });
    const finalLegend = fixtures.map((f, fi) => {
        const v = idx(curve[curve.length - 1], f) * 100;
        return { label: `${f} ${v.toFixed(1)}%`, color: colors[f] ?? [C.blue, C.teal, C.violet][fi % 3] };
    });
    out.push(legendRow(finalLegend, left, 86));
    out.push(`<text x="32" y="${height - 26}" class="small">纵轴 = 相对首轮基准的分配百分比（100 = 基准）；横轴下方小字 = 相对上一轮的百分比变化（${esc(fixtures.join(" / "))}）；${esc(note)}</text>`);
    return svgDoc(height, title, subtitle, out.join("\n"));
}

function allocChart({ title, subtitle, fixtures, note }) {
    const labelX = 52, plotX = 190, plotW = 900, top = 128;
    const series = fixtures.series;
    const rowH = series.length * 22 + 34;
    const height = top + fixtures.rows.length * rowH + 80;
    const maxVal = Math.max(...fixtures.rows.flatMap(r => series.map(s => r.values[s.key]))) * 1.04;
    const xFor = v => plotX + (v / maxVal) * plotW;
    const ticks = niceTicks(maxVal, 6);
    const out = [];
    for (const t of ticks) {
        const x = xFor(t);
        out.push(`<line x1="${x.toFixed(1)}" y1="${top - 8}" x2="${x.toFixed(1)}" y2="${top + fixtures.rows.length * rowH + 2}" stroke="${t === 0 ? C.grid : "#eef2f7"}"/>`);
        out.push(`<text x="${x.toFixed(1)}" y="${top - 16}" class="axis" text-anchor="middle">${t >= 100 ? `${(t / 1e6).toFixed(0)}M` : `${(t / 1e6).toFixed(1)}M`}</text>`);
    }
    out.push(legendRow(series.map(s => ({ label: s.label, color: s.color })), plotX, 82));
    fixtures.rows.forEach((row, i) => {
        const y = top + i * rowH;
        if (i % 2 === 0) out.push(`<rect x="20" y="${y + 1}" width="${W - 40}" height="${rowH - 2}" rx="6" fill="${C.band}"/>`);
        out.push(`<text x="${labelX}" y="${y + 20}" class="label-strong" style="font-size:14px">${esc(row.fixture)}</text>`);
        out.push(`<text x="${labelX}" y="${y + 39}" class="small">对 r93 ${pct(row.changeVsR93Pct, 2)}</text>`);
        series.forEach((s, j) => {
            const v = row.values[s.key];
            const by = y + 10 + j * 22;
            const w = Math.max(2, xFor(v) - plotX);
            out.push(`<g><title>${esc(`${row.fixture} · ${s.label}: ${v.toLocaleString("en-US")} B`)}</title>`);
            out.push(`<rect x="${plotX}" y="${by}" width="${w.toFixed(1)}" height="14" rx="4" fill="${s.color}"/>`);
            out.push(`<text x="${(plotX + w + 8).toFixed(1)}" y="${by + 11.5}" class="small" style="fill:${C.body};font-weight:600">${(v / 1e6).toFixed(2)} MB</text>`);
            out.push(`</g>`);
        });
    });
    out.push(`<text x="32" y="${height - 24}" class="small">CLR allocated bytes（--checkers 1，3 次交替中位）；${esc(note)}</text>`);
    return svgDoc(height, title, subtitle, out.join("\n"));
}

function buildRound(r) {
    const data = readData(r);
    const outDir = path.join(root, `docs/charts/r${r}`);
    mkdirSync(outDir, { recursive: true });
    const tsrs = data.tsrs;
    const base = data.base;
    const prev = r === 107 ? 93 : r - 1;
    const tsrsRows = tsrs.rows.map(row => ({ ...row, group: row.group ?? groupOf(row.name) }));
    const baseRows = base.rows.map(row => ({ ...row, group: row.group ?? groupOf(row.name) }));
    const counted = tsrsRows.filter(x => x.group !== "excluded");
    const allGeo = tsrs.allGeo ?? geomean(counted.map(x => x.ratio));
    const rssGeo = tsrs.rssGeo ?? geomean(counted.map(x => x.rssMineMiB / x.rssTsrsMiB));
    const baseCounted = baseRows.filter(x => x.group !== "excluded");
    const baseGeo = base.allGeo ?? geomean(baseCounted.map(x => x.ratio));
    const baseRssGeo = base.rssGeo ?? (baseCounted.every(x => x.rssAfterMiB && x.rssBeforeMiB) ? geomean(baseCounted.map(x => x.rssAfterMiB / x.rssBeforeMiB)) : null);
    const controlP95 = tsrs.controlP95;
    const baseP95 = base.controlP95;

    writeFileSync(path.join(outDir, "ratio-vs-tsrs.svg"), hbarRatio({
        title: `r${r} 全量对比：各负载本仓 ÷ tsrs PGO（按比值从高到低）`,
        subtitle: `15 对交替、同批；控制组 p95 ${(controlP95 * 100).toFixed(2)}%，绝对耗时仅方向参考；绿色虚线 1.0 = 追平，红色 1.15 = 表示层阈值`,
        rows: tsrsRows,
        xMax: 2.0,
        refLines: [{ value: 1.0, color: C.green, label: "1.0 追平" }, { value: 1.15, color: C.red, label: "1.15", dash: "3 4" }],
        colorFn: row => groupColor[row.group],
        legend: Object.entries(groupLabel).map(([key, label]) => ({ color: groupColor[key], label })),
        tooltip: row => `${row.name}: 本仓 ${row.mineMs.toFixed(1)} ms / tsrs ${row.tsrsMs.toFixed(1)} ms = ${row.ratio.toFixed(3)}`,
        sorted: true,
    }));

    writeFileSync(path.join(outDir, "duration-vs-tsrs.svg"), hbarDual({
        title: `r${r} 对 tsrs PGO：各负载绝对耗时中位数`,
        subtitle: `蓝 = 本仓 r${r}-final，橙 = tsrs PGO 本地重建；控制组 p95 ${(controlP95 * 100).toFixed(2)}%，部分配对存在外部污染`,
        rows: tsrsRows.map(row => ({ name: row.name, group: row.group, a: row.mineMs, b: row.tsrsMs, ratio: row.ratio })),
        unit: "ms", colorA: C.blue, colorB: C.orange, labelA: `本仓 r${r}-final`, labelB: "tsrs PGO", ratioMode: "time",
        note: "柱端数字为各负载中位耗时（ms），最右列为 本仓 ÷ tsrs",
    }));

    writeFileSync(path.join(outDir, "rss-vs-tsrs.svg"), hbarDual({
        title: `r${r} 峰值 RSS：本仓 vs tsrs PGO`,
        subtitle: `同批配对中位数；本仓对 tsrs 的 21 项 RSS 几何倍数 = ${rssGeo.toFixed(3)}×`,
        rows: tsrsRows.map(row => ({ name: row.name, group: row.group, a: row.rssMineMiB, b: row.rssTsrsMiB, ratio: row.ratio })),
        unit: "MiB", colorA: C.blue, colorB: C.orange, labelA: `本仓 r${r}-final`, labelB: "tsrs PGO", ratioMode: "rss",
        note: "柱端数字为峰值 RSS（MiB），最右列为 本仓 ÷ tsrs；≥1.5× 标红",
    }));

    // geomean 历史：从可用的 built 报告数据汇总，缺省回退到已知锚点。
    const anchors = [
        { label: "r92", value: 1.4550 }, { label: "r93", value: 1.4189 }, { label: "r105/106", value: 1.3676 },
    ];
    const history = [...anchors];
    for (let rr = 107; rr <= r; rr++) {
        let v = null;
        try { const d = readData(rr); v = d.tsrs?.allGeo ?? null; } catch { /* old build missing */ }
        if (v == null) continue;
        history.push({ label: `r${rr}`, value: v });
    }
    if (!history.some(p => p.label === `r${r}`)) history.push({ label: `r${r}`, value: allGeo });
    writeFileSync(path.join(outDir, "geomean-history.svg"), histChart({
        title: "历轮对 tsrs PGO 的 21 项 geomean 趋势（越低越好）",
        subtitle: `21 项负载几何平均（排除 tiny-files-incremental-edit）；当前 r${r} = ${allGeo.toFixed(4)}`,
        points: history,
        note: `r${r} 控制组 p95 ${(controlP95 * 100).toFixed(2)}%，外部噪声时段仅作方向参考。`,
    }));

    const vsName = r === 107 ? "vs-r93-ratio.svg" : `vs-r${prev}.svg`;
    writeFileSync(path.join(outDir, vsName), hbarRatio({
        title: `r${r}-final 对 r${prev}-final：各负载中位耗时比（after ÷ before，越低越好）`,
        subtitle: `15 对交替、同批；控制组 p95 ${(baseP95 * 100).toFixed(2)}%；绿色 = 更快，红色 = 更慢`,
        rows: baseRows,
        xMax: 1.35,
        refLines: [{ value: 1.0, color: C.green, label: "1.0 无变化" }],
        colorFn: row => (row.group === "excluded" ? groupColor.excluded : row.ratio <= 1 ? C.green : C.red),
        valueText: row => ({ main: row.ratio.toFixed(3), sub: row.ci ? `[${row.ci[0].toFixed(2)}, ${row.ci[1].toFixed(2)}]` : "" }),
        tooltip: row => `${row.name}: before ${row.beforeMs.toFixed(1)} ms → after ${row.afterMs.toFixed(1)} ms = ${row.ratio.toFixed(3)}`,
    }));

    // 确定性分配图：统一推导系列（旧轮 before/after，新轮 rXXBytes）。
    const fixtures = data.alloc.fixtures;
    const series = [];
    if (fixtures[0].beforeBytes != null) {
        series.push({ key: "beforeBytes", label: "r93 基线", color: C.faint });
        series.push({ key: "afterBytes", label: `r${r}-final`, color: C.blue });
    } else {
        const roundKeys = Object.keys(fixtures[0]).filter(k => /^r\d+Bytes$/.test(k)).map(k => ({ key: k, round: Number(k.slice(1, -5)) })).sort((a, b) => a.round - b.round);
        const keep = roundKeys.filter(x => x.round === 93 || x.round >= r - 2);
        for (const k of keep) {
            const isBase = k.round === 93, isLast = k.round === r;
            series.push({ key: k.key, label: isBase ? "r93 基线" : `r${k.round}-final`, color: isBase ? C.faint : isLast ? C.blue : C.blueSoft });
        }
    }
    const allocRows = fixtures.map(f => {
        const values = {};
        for (const s of series) values[s.key] = f[s.key];
        return { fixture: f.fixture, values, changeVsR93Pct: f.changeVsR93Pct ?? (series.length > 1 ? secondChange(f, series) : 0) };
    });
    const allocName = r === 107 ? "alloc.svg" : "alloc-vs-r93.svg";
    writeFileSync(path.join(outDir, allocName), allocChart({
        title: `确定性分配：CLR allocated bytes（r93 基线对比）`,
        subtitle: `同一夹具、同参数、逐字节产物一致；${r} 相对 r93 的下降幅度见左侧标注`,
        fixtures: { rows: allocRows, series },
        note: "不受机器负载影响，是强证据；数值为 3 次交替运行的中位数",
    }));

    let curveNote = "";
    if (data.curve && data.curve.length) {
        const curveFixtures = Object.keys(data.curve[0].fixtures);
        const last = data.curve[data.curve.length - 1];
        const first = data.curve[0];
        curveNote = `final 相对基线：${curveFixtures.map(f => `${f} ${((last.fixtures[f] / first.fixtures[f] - 1) * 100).toFixed(2)}%`).join(" / ")}`;
        writeFileSync(path.join(outDir, "optimization-curve.svg"), curveChart({
            title: `r${r} 优化曲线：确定性分配逐轮下降`,
            subtitle: `CLR allocated bytes，--checkers 1，3 次交替中位；纵轴为相对首轮基准的百分比（越低越好）`,
            curve: data.curve,
            fixtures: curveFixtures,
            note: curveNote,
        }));
    }

    // 汇总页数据
    const allocDelta = {};
    for (const f of fixtures) {
        allocDelta[f.fixture] = f.changeVsR93Pct ?? (f.beforeBytes ? ((f.afterBytes - f.beforeBytes) / f.beforeBytes) * 100 : null);
    }
    const allocLatest = fixtures.map(f => f.afterBytes ?? f[`r${r}Bytes`]);
    const seriesHtml = (name) => `<img src="${name}" alt="${name.replace(".svg", "")}">`;
    const reportName = r === 107 ? "csharp-perf-report-r107-full-comparison.md" : `csharp-perf-report-r${r}-optimization.md`;
    const html = `<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>r${r} 性能图表总览</title>
<style>
:root{--ink:#0f172a;--body:#334155;--muted:#64748b;--line:#e2e8f0;--blue:#2563eb;--green:#059669;--red:#dc2626;--amber:#d97706;--card:#ffffff;--bg:#f1f5f9}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--body);font-family:'Inter','Segoe UI','Microsoft YaHei',sans-serif;line-height:1.55}
.hero{background:linear-gradient(135deg,#0f172a 0%,#1e3a8a 100%);color:#fff;padding:38px 24px 30px}
.wrap{max-width:1320px;margin:0 auto;padding:0 24px}
.hero h1{margin:0 0 8px;font-size:30px;letter-spacing:-.4px}
.hero p{margin:0;color:#cbd5e1;font-size:14px;max-width:980px}
.kpis{display:grid;grid-template-columns:repeat(4,1fr);gap:14px;margin-top:24px}
.kpi{background:rgba(255,255,255,.1);border:1px solid rgba(255,255,255,.16);border-radius:12px;padding:14px 16px;backdrop-filter:blur(4px)}
.kpi .label{font-size:12px;color:#cbd5e1;margin-bottom:4px}
.kpi .num{font-size:25px;font-weight:750;letter-spacing:-.5px;font-variant-numeric:tabular-nums}
.kpi .num.sm{font-size:21px}
.kpi .note{font-size:11.5px;color:#94a3b8;margin-top:2px}
main{padding:26px 0 48px}
.card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:18px 20px 16px;margin:0 0 20px;box-shadow:0 1px 2px rgba(15,23,42,.04),0 8px 24px rgba(15,23,42,.04)}
.card h2{margin:0 0 4px;font-size:17px;color:var(--ink);letter-spacing:-.2px}
.card .desc{margin:0 0 12px;font-size:12.5px;color:var(--muted)}
.card img{display:block;width:100%;height:auto;border-radius:8px}
.nav{display:flex;flex-wrap:wrap;gap:8px;margin:18px 0 0}
.nav a{color:#dbeafe;text-decoration:none;font-size:12px;border:1px solid rgba(255,255,255,.2);border-radius:999px;padding:4px 11px}
.nav a:hover{background:rgba(255,255,255,.12)}
.grid{display:grid;grid-template-columns:1fr 1fr;gap:20px}
.grid .card{margin:0}
.insight{background:#eff6ff;border:1px solid #bfdbfe;border-radius:12px;padding:14px 16px;font-size:13px;color:#1e3a8a;margin-bottom:20px}
.insight b{color:#1d4ed8}
.foot{font-size:12px;color:var(--muted);border-top:1px solid var(--line);margin-top:26px;padding-top:16px}
.foot code{background:#e2e8f0;padding:1px 6px;border-radius:4px;color:#334155}
@media (max-width:900px){.kpis{grid-template-columns:1fr 1fr}.grid{grid-template-columns:1fr}.hero h1{font-size:24px}}
@media print{body{background:#fff}.hero{background:#0f172a}.card{box-shadow:none;break-inside:avoid}.nav{display:none}}
</style>
</head>
<body>
<header class="hero"><div class="wrap">
<h1>r${r} 性能图表总览</h1>
<p>本仓 <code>r${r}-final</code> 对 <code>tsrs PGO</code>（3779050 本地 PGO 重建）与 <code>r${prev}-final</code>。对 tsrs 的 21 项 geomean = <b>${allGeo.toFixed(4)}</b>（控制组 p95 ${(controlP95 * 100).toFixed(2)}%），对 r${prev}-final geomean = <b>${baseGeo.toFixed(4)}</b>（控制组 p95 ${(baseP95 * 100).toFixed(2)}%）。耗时受外部噪声影响时仅作方向参考，确定性分配与逐字节门禁为强证据。</p>
<div class="kpis">
<div class="kpi"><div class="label">对 tsrs geomean</div><div class="num">${allGeo.toFixed(4)}</div><div class="note">1.0 = 追平 · 越低越好</div></div>
<div class="kpi"><div class="label">对 r${prev} geomean</div><div class="num">${baseGeo.toFixed(4)}</div><div class="note">${baseGeo <= 1 ? "本轮整体更快" : "本轮整体略慢"} · 控制组 p95 ${(baseP95 * 100).toFixed(2)}%</div></div>
<div class="kpi"><div class="label">确定性分配（对 r93）</div><div class="num sm">${fixtures.map((f, i) => `${pct(allocDelta[f.fixture], 1)}`).join(" / ")}</div><div class="note">${fixtures.map(f => f.fixture).join(" / ")}</div></div>
<div class="kpi"><div class="label">峰值 RSS 对 tsrs</div><div class="num">${rssGeo.toFixed(2)}×</div><div class="note">21 项几何倍数，越低越好</div></div>
</div>
<nav class="nav">
${data.curve && data.curve.length ? '<a href="#curve">优化曲线</a>' : ""}
<a href="#alloc">确定性分配</a><a href="#ratio">耗时比值</a><a href="#duration">绝对耗时</a><a href="#rss">峰值 RSS</a><a href="#vs">对 r${prev}</a><a href="#history">geomean 趋势</a>
</nav>
</div></header>
<main class="wrap">
<div class="insight"><b>怎么读：</b>比值图越靠左越好（1.0 绿色虚线 = 与 tsrs 追平，1.15 红色虚线 = 表示层改造参考阈值）；确定性分配图不受机器负载影响，是判断真实优化幅度的主证据；控制组 p95 越接近 0 说明测量窗口越干净。</div>
${data.curve && data.curve.length ? `<section class="card" id="curve"><h2>1. 优化曲线：确定性分配逐轮下降</h2><p class="desc">每轮相对首轮基准的分配百分比，三条线分别对应 medium、huge-file、declarations；横轴下方小字是相对上一轮的降幅。</p>${seriesHtml("optimization-curve.svg")}</section>` : ""}
<section class="card" id="alloc"><h2>${data.curve && data.curve.length ? "2" : "1"}. 确定性分配：r93 基线 vs 后续各轮</h2><p class="desc">CLR allocated bytes，--checkers 1、3 次交替中位；同一夹具同参数、逐字节产物一致，完全可复现。</p>${seriesHtml(allocName)}</section>
<section class="card" id="ratio"><h2>${data.curve && data.curve.length ? "3" : "2"}. 各负载耗时比值（本仓 ÷ tsrs，从慢到快排序）</h2><p class="desc">柱越短越好；颜色区分负载族，黑色竖线为 95% 配对 bootstrap 置信区间；带 * 的 tiny-files-incremental-edit 不计入 21 项 geomean。</p>${seriesHtml("ratio-vs-tsrs.svg")}</section>
<section class="card" id="duration"><h2>${data.curve && data.curve.length ? "4" : "3"}. 绝对耗时对比（ms，中位数）</h2><p class="desc">蓝色为本仓、橙色为 tsrs PGO；最右列给出单负载耗时比，便于直接定位差距最大的负载。</p>${seriesHtml("duration-vs-tsrs.svg")}</section>
<section class="card" id="rss"><h2>${data.curve && data.curve.length ? "5" : "4"}. 峰值 RSS 对比（MiB）</h2><p class="desc">同批配对中位数；最右列为 RSS 倍数，≥1.5× 标红。</p>${seriesHtml("rss-vs-tsrs.svg")}</section>
<section class="card" id="vs"><h2>${data.curve && data.curve.length ? "6" : "5"}. r${r}-final 对 r${prev}-final 的逐负载耗时比</h2><p class="desc">after ÷ before，低于 1.0 表示本轮更快（绿色），高于 1.0 表示更慢（红色）。</p>${seriesHtml(vsName)}</section>
<section class="card" id="history"><h2>${data.curve && data.curve.length ? "7" : "6"}. 历轮对 tsrs 的 21 项 geomean 趋势</h2><p class="desc">从 r92 到 r${r} 的总体差距变化；1.0 为追平线，1.15 为表示层改造阈值参考线。</p>${seriesHtml("geomean-history.svg")}</section>
<footer class="foot">
<p>测量协议：<code>docs/csharp-perf-method.md</code>；原始数据：<code>built/perf-r${r}/</code>；报告：<code>docs/${reportName}</code>。当前控制组 p95 为 ${(controlP95 * 100).toFixed(2)}%，若大于 10% 表示测量窗口噪声超过 G0 目标，绝对值需谨慎解读。</p>
</footer>
</main></body></html>
`;
    writeFileSync(path.join(outDir, "index.html"), html);
    console.log(`r${r}: charts generated -> docs/charts/r${r} (allGeo=${allGeo.toFixed(4)}, rssGeo=${rssGeo.toFixed(3)})`);
}

function secondChange(f, series) {
    // 旧轮 alloc：用 before/after 计算
    if (f.beforeBytes && f.afterBytes) return ((f.afterBytes - f.beforeBytes) / f.beforeBytes) * 100;
    const keys = series.map(s => s.key);
    if (keys.includes("r93Bytes") && keys.length > 1) {
        const last = series[series.length - 1].key;
        return ((f[last] - f.r93Bytes) / f.r93Bytes) * 100;
    }
    return 0;
}

for (const r of rounds) buildRound(r);
