import { ModalDialog } from "../../../components/ModalDialog";
import { Tabs, type Tab } from "./Tabs";

const SettingsDialog = ({
  title,
  tabs,
  onClose,
}: {
  title: string;
  tabs: Tab[];
  onClose: () => void;
}) => (
  <ModalDialog
    title={title}
    onClose={onClose}
    className="w-[min(680px,calc(100vw-32px))]"
  >
    <Tabs tabs={tabs} />
  </ModalDialog>
);

export { SettingsDialog };
