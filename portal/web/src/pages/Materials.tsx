import { useMutation, useQuery } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { api, withRepo } from "../api/client";
import { useMe } from "../api/hooks";
import { gramsPerPound } from "../lib/weight";
import { PageHead } from "../layout/Shell";
import { Button, Card, Dialog, Input, LoadError, Notice, Select, Skeleton, TextArea, errorText } from "../ui";

interface Profile {
  name: string;
  kind: "stock" | "print";
  densityKgM3: number;
  filament?: string;
  printSettings?: string;
  notes?: string;
  sampleGrams?: number;
  sampleCm3?: number;
}

interface Catalog {
  sha: string | null;
  profiles: Profile[];
}

const densityLabel = "Density (kg/m\u00b3)";
const empty: Profile = { name: "", kind: "stock", densityKgM3: 0 };
const number = (value: string) => value === "" ? undefined : Number(value);

export function MaterialsPage() {
  const admin = useMe().data?.admin;
  const endpoint = withRepo("/materials");
  const query = useQuery({ queryKey: ["materials", endpoint], queryFn: () => api<Catalog>(endpoint) });
  const [draft, setDraft] = useState<Profile | null>(null);
  const [samplePounds, setSamplePounds] = useState<string | null>(null);
  const [existingName, setExistingName] = useState<string>();
  const [sha, setSha] = useState<string | null>(null);
  const save = useMutation({
    mutationFn: (profiles: Profile[]) => api<Catalog>(withRepo("/admin/materials"), { method: "PUT", json: { sha, profiles } }),
    onSuccess: () => { setDraft(null); void query.refetch(); },
  });

  function edit(profile?: Profile) {
    save.reset();
    setExistingName(profile?.name);
    setSha(query.data?.sha ?? null);
    setDraft({ ...(profile ?? empty) });
    setSamplePounds(null);
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    if (!draft || !query.data) return;
    const profile = { ...draft, name: draft.name.trim(), sampleGrams };
    if (profile.kind === "stock") {
      profile.filament = profile.printSettings = undefined;
      profile.sampleGrams = profile.sampleCm3 = undefined;
    }
    save.mutate([...query.data.profiles.filter(p => p.name !== existingName), profile]);
  }

  const sampleGrams = samplePounds == null ? draft?.sampleGrams :
    samplePounds === "" ? undefined : Number(samplePounds) * gramsPerPound;
  const displayedPounds = samplePounds ??
    (draft?.sampleGrams == null ? "" : Number((draft.sampleGrams / gramsPerPound).toPrecision(10)));
  const calculated = draft?.kind === "print" && sampleGrams && sampleGrams > 0 && draft.sampleCm3 && draft.sampleCm3 > 0
    ? sampleGrams * 1000 / draft.sampleCm3 : undefined;
  return (
    <>
      <PageHead title="Materials" sub="Shared materials and 3D print profiles for SOLIDWORKS."
        actions={admin && query.isSuccess && <Button kind="primary" onClick={() => edit()}>Add material</Button>} />
      <Card>
        {query.isPending ? <Skeleton rows={4} label="Loading materials" /> :
          query.isError ? <LoadError error={query.error} retry={query.refetch} /> :
          query.data.profiles.length === 0 ? <p className="card-body">No materials are set up yet.</p> :
          <div className="table-wrap">
            <table className="table">
              <thead><tr><th>Name</th><th>{densityLabel}</th><th>Details</th>{admin && <th>Edit</th>}</tr></thead>
              <tbody>{[...query.data.profiles].sort((a, b) => a.name.localeCompare(b.name)).map(p => (
                <tr key={p.name}><td>{p.name}</td><td>{p.densityKgM3.toLocaleString()}</td>
                  <td>
                    <div className="material-details">
                      {p.filament && p.filament !== p.name && <div><strong>Filament</strong> {p.filament}</div>}
                      {p.printSettings && <div><strong>Printer and slicer</strong> {p.printSettings}</div>}
                      {p.notes && <div><strong>Notes</strong> {p.notes}</div>}
                      {p.kind === "stock" && !p.notes && <span className="muted">Stock material</span>}
                    </div>
                  </td>
                  {admin && <td><Button onClick={() => edit(p)} aria-label={`Edit ${p.name}`}>Edit</Button></td>}</tr>
              ))}</tbody>
            </table>
          </div>}
      </Card>
      <Dialog open={draft != null} title={existingName ? "Edit material" : "Add material"} onClose={() => setDraft(null)}
        footer={<><Button onClick={() => setDraft(null)}>Cancel</Button>
          <Button kind="primary" type="submit" form="material-form" disabled={save.isPending}>Save material</Button></>}>
        {draft && <form id="material-form" className="stack" onSubmit={submit}>
          {save.isError && <Notice kind="error" title="Could not save material">{errorText(save.error)}</Notice>}
          <Input label="Name" value={draft.name} readOnly={existingName != null} required maxLength={80}
            onChange={e => setDraft({ ...draft, name: e.target.value })} />
          <Select label="Type" value={draft.kind} onChange={e => setDraft({ ...draft, kind: e.target.value as Profile["kind"] })}>
            <option value="stock">Stock</option><option value="print">3D print</option>
          </Select>
          {draft.kind === "print" && <>
            <Input label="Filament" value={draft.filament ?? ""} required onChange={e => setDraft({ ...draft, filament: e.target.value })} />
            <TextArea label="Printer and slicer settings" value={draft.printSettings ?? ""} required
              onChange={e => setDraft({ ...draft, printSettings: e.target.value })} />
            <Input label="Sample weight (lbs)" type="number" step="any" min="0.000000001" value={displayedPounds}
              onChange={e => setSamplePounds(e.target.value)} />
            <Input label={"Sample model volume (cm\u00b3)"} type="number" step="any" min="0.000001" value={draft.sampleCm3 ?? ""}
              help="Copy the model volume from the SOLIDWORKS data card."
              onChange={e => setDraft({ ...draft, sampleCm3: number(e.target.value) })} />
          </>}
          <Input label={densityLabel} type="number" step="any" min="0.000001" required
            readOnly={calculated != null} value={calculated ?? (draft.densityKgM3 || "")}
            onChange={e => setDraft({ ...draft, densityKgM3: Number(e.target.value) })} />
          <TextArea label="Notes" value={draft.notes ?? ""} onChange={e => setDraft({ ...draft, notes: e.target.value })} />
        </form>}
      </Dialog>
    </>
  );
}
