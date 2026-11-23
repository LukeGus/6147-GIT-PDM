// Makes Icons.g.cs: Lucide icons as WPF path data, from the lucide-react the portal pins (same icons, same shapes).
// Run: node addin/Pdm.AddIn/Icons/make-icons.mjs   (needs npm ci in portal/web first)
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const lucide = join(here, "..", "..", "..", "portal", "web", "node_modules", "lucide-react");
const version = JSON.parse(readFileSync(join(lucide, "package.json"), "utf8")).version;

const names = [
  "pencil", "lock", "cloud-download", "file-pen", "circle-dashed", "badge-check", "rotate-ccw", "trash-2", "check",
  "file-plus", "clock", "cloud", "refresh-cw", "download", "upload", "undo-2", "folder", "folder-open", "file",
  "chevron-right", "chevron-down", "triangle-alert", "info", "x", "log-out", "vault", "external-link", "circle-alert",
];

const n = (v) => Number(v);
const fmt = (v) => String(Math.round(v * 1000) / 1000);

function circle(cx, cy, rx, ry) {
  return `M${fmt(cx - rx)} ${fmt(cy)} A${fmt(rx)} ${fmt(ry)} 0 1 0 ${fmt(cx + rx)} ${fmt(cy)} A${fmt(rx)} ${fmt(ry)} 0 1 0 ${fmt(cx - rx)} ${fmt(cy)} Z`;
}

function rect(a) {
  const x = n(a.x ?? 0), y = n(a.y ?? 0), w = n(a.width), h = n(a.height);
  const r = Math.min(n(a.rx ?? a.ry ?? 0), w / 2, h / 2);
  if (!r) return `M${fmt(x)} ${fmt(y)} H${fmt(x + w)} V${fmt(y + h)} H${fmt(x)} Z`;
  return `M${fmt(x + r)} ${fmt(y)} H${fmt(x + w - r)} A${fmt(r)} ${fmt(r)} 0 0 1 ${fmt(x + w)} ${fmt(y + r)} ` +
    `V${fmt(y + h - r)} A${fmt(r)} ${fmt(r)} 0 0 1 ${fmt(x + w - r)} ${fmt(y + h)} H${fmt(x + r)} ` +
    `A${fmt(r)} ${fmt(r)} 0 0 1 ${fmt(x)} ${fmt(y + h - r)} V${fmt(y + r)} A${fmt(r)} ${fmt(r)} 0 0 1 ${fmt(x + r)} ${fmt(y)} Z`;
}

function points(p, close) {
  const nums = p.trim().split(/[\s,]+/).map(n);
  let d = "";
  for (let i = 0; i < nums.length; i += 2) d += (i === 0 ? "M" : " L") + fmt(nums[i]) + " " + fmt(nums[i + 1]);
  return d + (close ? " Z" : "");
}

// A path that starts with a relative "m" is absolute on its own, but not once joined after another shape.
// "m7.9 7.9 2.7 2.7" becomes "M7.9 7.9 l2.7 2.7".
function absoluteStart(d) {
  const m = d.match(/^\s*m([^a-zA-Z]*)(.*)$/s);
  if (!m) return d;
  const nums = m[1].match(/-?(?:\d+\.?\d*|\.\d+)(?:e-?\d+)?/g) ?? [];
  const rest = nums.slice(2);
  return `M${nums[0]} ${nums[1]}` + (rest.length ? ` l${rest.join(" ")}` : "") + " " + m[2];
}

function toPath([tag, a]) {
  switch (tag) {
    case "path": return absoluteStart(a.d).trim();
    case "circle": return circle(n(a.cx), n(a.cy), n(a.r), n(a.r));
    case "ellipse": return circle(n(a.cx), n(a.cy), n(a.rx), n(a.ry));
    case "rect": return rect(a);
    case "line": return `M${a.x1} ${a.y1} L${a.x2} ${a.y2}`;
    case "polyline": return points(a.points, false);
    case "polygon": return points(a.points, true);
    default: throw new Error("Unknown element " + tag);
  }
}

const rows = [];
for (const name of names) {
  // Some names only point at another icon, for example trash-2 at trash.
  let file = join(lucide, "dist", "esm", "icons", name + ".mjs");
  const alias = readFileSync(file, "utf8").match(/export \{ default \} from '\.\/(.+)\.mjs'/);
  if (alias) file = join(lucide, "dist", "esm", "icons", alias[1] + ".mjs");
  const mod = await import(pathToFileURL(file).href);
  const d = mod.__iconData.node.map(toPath).join(" ");
  rows.push(`            ["${name}"] = "${d}",`);
}

const out = `// Made by make-icons.mjs from lucide-react ${version} (ISC license). Do not edit by hand.
using System.Collections.Generic;

namespace Frc6147.Pdm.AddIn
{
    internal static class IconData
    {
        public const string LucideVersion = "${version}";

        public static readonly Dictionary<string, string> Paths = new Dictionary<string, string>
        {
${rows.join("\n")}
        };
    }
}
`;
writeFileSync(join(here, "Icons.g.cs"), out.replace(/\n/g, "\r\n"));
console.log(`Wrote ${names.length} icons from lucide-react ${version}`);
