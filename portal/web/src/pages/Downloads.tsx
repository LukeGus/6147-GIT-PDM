import { Download } from "lucide-react";
import { useAddin } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { Card, Icon, LoadError, Skeleton } from "../ui";

export function DownloadsPage() {
  const addin = useAddin();
  return (
    <>
      <PageHead title="Downloads" />
      <Card title="6147 PDM for SOLIDWORKS">
        <div className="card-body">
          {addin.isPending ? <Skeleton rows={2} label="Loading downloads" /> :
            addin.isError ? <LoadError error={addin.error} retry={addin.refetch} /> :
            addin.data.downloadUrl ? (
              <a className="btn btn--primary" href={addin.data.downloadUrl}>
                <Icon icon={Download} /> Get 6147 PDM for Windows
              </a>
            ) : <p>The installer is unavailable. Ask a team admin.</p>}
        </div>
      </Card>
    </>
  );
}
