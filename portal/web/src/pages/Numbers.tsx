import { Hash } from "lucide-react";
import { useState } from "react";
import { useMyNumbers, useNewNumber, useSubsystems } from "../api/hooks";
import type { NumberReservation } from "../api/types";
import { PageHead } from "../layout/Shell";
import { Button, Card, CopyButton, EmptyState, Input, LoadError, Notice, PartNumber, Select, Skeleton, Time, errorText } from "../ui";

function fileName(r: NumberReservation) {
  return `${r.number} ${r.description?.trim() || "Description"}`;
}

export function NumbersPage() {
  const subs = useSubsystems();
  const mine = useMyNumbers();
  const make = useNewNumber();
  const [sub, setSub] = useState("");
  const [kind, setKind] = useState<"part" | "assembly">("part");
  const [desc, setDesc] = useState("");
  const [tried, setTried] = useState(false);
  const chosen = sub || subs.data?.[0]?.code || "";

  const submit = (e: { preventDefault(): void }) => {
    e.preventDefault();
    setTried(true);
    if (!chosen || !desc.trim()) return;
    make.mutate({ subsystem: chosen, kind, description: desc.trim() }, { onSuccess: () => setDesc("") });
  };

  const got = make.data;
  return (
    <>
      <PageHead title="New part number" sub="Get a number without SOLIDWORKS, for example to label a part or plan a design." />
      <div className="grid-2">
        <Card title="Get a number">
          {subs.isPending ? (
            <Skeleton rows={4} label="Loading subsystems" />
          ) : subs.isError ? (
            <LoadError error={subs.error} retry={subs.refetch} />
          ) : subs.data.length === 0 ? (
            <div className="card-body">
              <Notice kind="warning" title="No subsystems yet">
                <p>An admin needs to add subsystems first, under Admin.</p>
              </Notice>
            </div>
          ) : (
            <form className="form" onSubmit={submit} noValidate>
              <div className="form-row">
                <Select label="Subsystem" value={chosen} onChange={(e) => setSub(e.target.value)}>
                  {subs.data.map((s) => (
                    <option key={s.code} value={s.code}>
                      {s.code} {s.name}
                    </option>
                  ))}
                </Select>
                <Select
                  label="Type"
                  value={kind}
                  onChange={(e) => setKind(e.target.value as "part" | "assembly")}
                  help={kind === "assembly" ? "Assemblies get numbers that end in 00." : "Drawings use the number of their part."}
                >
                  <option value="part">Part</option>
                  <option value="assembly">Assembly</option>
                </Select>
              </div>
              <Input
                label="What is it?"
                placeholder="Bracket, Intake roller, Gusset plate"
                value={desc}
                maxLength={80}
                onChange={(e) => setDesc(e.target.value)}
                error={tried && !desc.trim() ? "Type a short name so the team knows what this number is for." : null}
                help="A few words. It becomes part of the file name."
              />
              {make.isError && (
                <Notice kind="error" title="Could not get a number">
                  <p>{errorText(make.error)}</p>
                </Notice>
              )}
              <div>
                <Button type="submit" kind="primary" icon={Hash} disabled={make.isPending}>
                  {make.isPending ? "Getting a number" : kind === "assembly" ? "Get assembly number" : "Get part number"}
                </Button>
              </div>
            </form>
          )}
          {got && (
            <div className="number-result" aria-live="polite">
              <span className="muted">Your new number</span>
              <PartNumber value={got.number} big />
              <div className="btn-row">
                <CopyButton text={got.number} label="Copy number" withText />
                <CopyButton text={fileName(got)} label="Copy file name" withText />
              </div>
              <p className="muted small">
                It is saved for you until <Time value={got.expiresAt} />. If no file uses it by then, it goes back.
              </p>
            </div>
          )}
        </Card>
        <Card title="My numbers">
          {mine.isPending ? (
            <Skeleton rows={4} label="Loading your numbers" />
          ) : mine.isError ? (
            <LoadError error={mine.error} retry={mine.refetch} />
          ) : mine.data.length === 0 ? (
            <EmptyState icon={Hash} title="You have no numbers yet">
              Numbers you get here or in SOLIDWORKS show up in this list.
            </EmptyState>
          ) : (
            <ul className="list">
              {mine.data.map((r) => (
                <li key={r.number}>
                  <div className="grow">
                    <p className="line">
                      <PartNumber value={r.number} />
                      <span>{r.description}</span>
                    </p>
                    <p className="muted small">
                      {r.usedAt ? (
                        <>
                          Used by a file <Time value={r.usedAt} />
                        </>
                      ) : (
                        <>
                          Not used yet. Goes back <Time value={r.expiresAt} />
                        </>
                      )}
                    </p>
                  </div>
                  <CopyButton text={r.number} label={`Copy ${r.number}`} />
                </li>
              ))}
            </ul>
          )}
        </Card>
      </div>
    </>
  );
}
