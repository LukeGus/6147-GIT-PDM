import { SearchX } from "lucide-react";
import { useNavigate, useSearchParams } from "react-router";
import { useSearch } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { Card, EmptyState, FileStateBadge, LoadError, PartNumber, Skeleton, Time } from "../ui";

export function SearchPage() {
  const [params] = useSearchParams();
  const q = (params.get("q") ?? "").trim();
  const res = useSearch(q);
  const nav = useNavigate();
  return (
    <>
      <PageHead title={q ? `Results for "${q}"` : "Search"} sub="Matches part numbers, names, folders and data card values." />
      <Card>
        {!q ? (
          <EmptyState icon={SearchX} title="Type in the search box at the top">
            Press / to jump there from anywhere.
          </EmptyState>
        ) : res.isPending ? (
          <Skeleton rows={6} label="Searching" />
        ) : res.isError ? (
          <LoadError error={res.error} retry={res.refetch} />
        ) : res.data.length === 0 ? (
          <EmptyState icon={SearchX} title={`Nothing matches "${q}"`}>
            Try part of a number like 0104, or one word of the name.
          </EmptyState>
        ) : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr>
                  <th>Number</th>
                  <th>Name</th>
                  <th>State</th>
                  <th className="hide-narrow">Folder</th>
                  <th className="hide-narrow">Changed</th>
                </tr>
              </thead>
              <tbody>
                {res.data.map(({ file }) => (
                  <tr key={file.id} className="is-link" onClick={() => nav(`/files/${file.id}`)}>
                    <td>
                      <PartNumber value={file.number} />
                    </td>
                    <td>
                      <a
                        href={`/files/${file.id}`}
                        onClick={(e) => {
                          e.preventDefault();
                          nav(`/files/${file.id}`);
                        }}
                      >
                        {file.description ?? file.name}
                      </a>
                    </td>
                    <td>
                      <FileStateBadge file={file} />
                    </td>
                    <td className="hide-narrow muted small">{file.path.split("/").slice(0, -1).join("/")}</td>
                    <td className="hide-narrow muted small nowrap">
                      <Time value={file.updatedAt} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </>
  );
}
