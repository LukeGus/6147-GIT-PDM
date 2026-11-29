import { Plus, X } from "lucide-react";
import { useEffect, useState } from "react";
import { useSearch } from "../api/hooks";
import type { Card, CardField, CardRules, Kind } from "../api/types";
import { Button, Input, PartNumber, Select } from "../ui";

function FieldInput({ f, value, onChange, release, lists }: {
  f: CardField; value: string; onChange: (v: string) => void; release?: boolean; lists: Record<string, string[]>;
}) {
  const needed = f.requiredAtCheckIn || (release && f.requiredAtRelease);
  const label = f.name + (needed ? "" : " (optional)");
  if (f.type === "list" && f.list) {
    const choices = lists[f.list] ?? [];
    return (
      <Select label={label} value={value} onChange={(e) => onChange(e.target.value)}>
        <option value="">Pick one</option>
        {value && !choices.includes(value) && <option value={value}>{value}</option>}
        {choices.map((c) => (
          <option key={c} value={c}>
            {c}
          </option>
        ))}
      </Select>
    );
  }
  return <Input label={label} value={value} onChange={(e) => onChange(e.target.value)} inputMode={f.type === "number" ? "decimal" : undefined} />;
}

function RefPicker({ onAdd }: { onAdd: (path: string) => void }) {
  const [text, setText] = useState("");
  const [q, setQ] = useState("");
  useEffect(() => {
    const t = setTimeout(() => setQ(text.trim()), 200);
    return () => clearTimeout(t);
  }, [text]);
  const hits = useSearch(q);
  return (
    <div className="stack-tight">
      <Input label="Add a part" placeholder="Number or name" value={text} onChange={(e) => setText(e.target.value)} />
      {q && hits.data && (
        <ul className="list">
          {hits.data.filter((h) => h.file.kind === "part" || h.file.kind === "assembly").slice(0, 6).map((h) => (
            <li key={h.file.id}>
              <div className="grow line">
                <PartNumber value={h.file.number} />
                <span className="ellipsis">{h.file.description ?? h.file.name}</span>
              </div>
              <Button icon={Plus} onClick={() => { onAdd(h.file.path); setText(""); }}>
                Add
              </Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

// The data card on the website. Fields the add-in fills are filled by the portal, so only the rest show here.
export function CardEditor({ kind, card, rules, onChange, release }: {
  kind: Kind; card: Card; rules: CardRules; onChange: (c: Card) => void; release?: boolean;
}) {
  const fields = rules.fields.filter((f) => f.appliesTo.includes(kind));
  const fileFields = fields.filter((f) => f.filledBy === "user" && f.level === "file");
  const configFields = kind === "drawing" ? [] : fields.filter((f) => f.filledBy === "user" && f.level === "configuration");
  const auto = fields.filter((f) => f.filledBy !== "user" && card.properties[f.name]);
  const setProp = (k: string, v: string) => onChange({ ...card, properties: { ...card.properties, [k]: v } });
  const setConfig = (name: string, k: string, v: string) =>
    onChange({
      ...card,
      configurations: card.configurations.map((c) => (c.name === name ? { ...c, properties: { ...c.properties, [k]: v } } : c)),
    });
  const refs = card.references;
  const setRefs = (r: Card["references"]) => onChange({ ...card, references: r });

  return (
    <div className="stack">
      {auto.length > 0 && (
        <p className="muted small">
          Filled in for you: {auto.map((f) => `${f.name} ${card.properties[f.name]}`).join(", ")}.
        </p>
      )}
      {fileFields.length > 0 && (
        <div className="card-grid">
          {fileFields.map((f) => (
            <FieldInput key={f.name} f={f} lists={rules.lists} release={release} value={card.properties[f.name] ?? ""} onChange={(v) => setProp(f.name, v)} />
          ))}
        </div>
      )}
      {configFields.length > 0 &&
        card.configurations.map((c) => (
          <div key={c.name} className="stack-tight">
            {card.configurations.length > 1 && <h3>Configuration {c.name}</h3>}
            <div className="card-grid">
              {configFields.map((f) => (
                <FieldInput key={f.name} f={f} lists={rules.lists} release={release} value={c.properties[f.name] ?? ""} onChange={(v) => setConfig(c.name, f.name, v)} />
              ))}
            </div>
          </div>
        ))}
      {kind === "assembly" && (
        <div className="stack-tight">
          <h3>Parts in this assembly</h3>
          <p className="muted small">The website cannot read this from the file. Keep it in step with what you added or removed, so the BOM stays right.</p>
          {refs.map((r, i) => (
            <div key={r.path + i} className="ref-row">
              <span className="mono small ellipsis" title={r.path}>
                {r.path.split("/").pop()}
                {r.configuration ? ` (${r.configuration})` : ""}
              </span>
              <Input
                label="Qty"
                type="number"
                min={1}
                value={String(r.quantity ?? 1)}
                onChange={(e) => setRefs(refs.map((x, j) => (j === i ? { ...x, quantity: Math.max(1, Number(e.target.value) || 1) } : x)))}
              />
              <Button kind="ghost" iconOnly icon={X} label={`Remove ${r.path.split("/").pop()}`} onClick={() => setRefs(refs.filter((_, j) => j !== i))} />
            </div>
          ))}
          <RefPicker onAdd={(path) => setRefs(refs.some((r) => r.path === path) ? refs : [...refs, { path, quantity: 1 }])} />
        </div>
      )}
    </div>
  );
}
