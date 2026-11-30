import { Download } from "lucide-react";
import { useAddin } from "../api/hooks";
import { PageHead } from "../layout/Shell";
import { Card, Icon, LoadError, Skeleton } from "../ui";

export function DownloadsPage() {
  const addin = useAddin();
  return (
    <>
      <PageHead title="Downloads" sub="The SOLIDWORKS add-in is optional. Everything also works on this website." />
      <Card title="6147 PDM for SOLIDWORKS">
        <div className="card-body stack">
          <p>On your own Windows laptop, the add-in puts the vault right in SOLIDWORKS: check out, check in and Get latest without leaving it.</p>
          <p className="muted small">School computers often cannot install it. Use the website there: open a file, choose Check out, download it, then use Check in when you are done.</p>
          {addin.isPending ? <Skeleton rows={2} label="Loading downloads" /> :
            addin.isError ? <LoadError error={addin.error} retry={addin.refetch} /> :
            addin.data.downloadUrl ? (
              <a className="btn btn--primary" href={addin.data.downloadUrl}>
                <Icon icon={Download} /> Get 6147 PDM for Windows
              </a>
            ) : <p>The installer is unavailable. Ask a team admin.</p>}
        </div>
      </Card>
      <Card title="Whole folders">
        <p className="card-body muted small">To get a lot of parts at once, open a category in the Library page and choose Download, or open any folder in Browse and choose Download folder.</p>
      </Card>
    </>
  );
}
