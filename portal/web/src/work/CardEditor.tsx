import { Plus, X } from "lucide-react";
import { useEffect, useState } from "react";
import { useSearch } from "../api/hooks";
import type { Card, CardField, CardRules, Kind } from "../api/types";
import { Button, Input, PartNumber, Select } from "../ui";

function FieldInput({ f, value, onChange, choices }: { f: CardField; value: string; onChange: (v: string) => void; choices: string[] | null }) {
  const label = f.name + (f.requiredAtCheckIn ? "" : f.requiredAtRelease ? " (needed to release)" : " (optional)");
  if (choices) {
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

// The data card on the website: only the fields a person fills in. Material comes from the team material list.
export function CardEditor({ kind, card, rules, materials, onChange, hideName }: {
  kind: Kind; card: Card; rules: CardRules; materials: string[]; onChange: (c: Card) => void; hideName?: boolean;
}) {
  const fields = rules.fields.filter((f) => f.appliesTo.includes(kind) && f.filledBy === "user");
  const fileFields = fields.filter((f) => f.level === "file" && !(hideName && f.name === "Name"));
  const configFields = kind === "drawing" ? [] : fields.filter((f) => f.level === "configuration");
  const choices = (f: CardField) =>
    f.name === "Material" && materials.length > 0 ? materials : f.type === "list" && f.list ? rules.lists[f.list] ?? [] : null;
  const setProp = (k: string, v: string) => onChange({ ...card, properties: { ...card.properties, [k]: v } });
  const setConfig = (name: string, k: string, v: string) =>
    onChange({
      ...card,
      configurations: card.configurations.map((c) => (c.name === name ? { ...c, properties: { ...c.properties, [k]: v } } : c)),
    });
  const refs = card.references;
  const setRefs = (r: Card["references"]) => onChange({ ...card, references: r });
  const configs = card.configurations.length ? card.configurations : [];

  return (
    <div className="stack">
      {fileFields.length > 0 && (
        <div className="card-grid">
          {fileFields.map((f) => (
            <FieldInput key={f.name} f={f} choices={choices(f)} value={card.properties[f.name] ?? ""} onChange={(v) => setProp(f.name, v)} />
          ))}
        </div>
      )}
      {configFields.length > 0 &&
        configs.map((c) => (
          <div key={c.name} className="stack-tight">
            {configs.length > 1 && <h3>Configuration {c.name}</h3>}
            <div className="card-grid">
              {configFields.map((f) => (
                <FieldInput key={f.name} f={f} choices={choices(f)} value={c.properties[f.name] ?? ""} onChange={(v) => setConfig(c.name, f.name, v)} />
              ))}
            </div>
          </div>
        ))}
      {kind === "part" && materials.length > 0 && (
        <p className="muted small">Picking a material sets the weight. SOLIDWORKS gets the same material the next time the file is opened with the 6147 tab.</p>
      )}
      {kind === "assembly" && (
        <div className="stack-tight">
          <h3>Parts in this assembly</h3>
          <p className="muted small">Keep this in step with the parts you added or removed, so the BOM stays right.</p>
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
