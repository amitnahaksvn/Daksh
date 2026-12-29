import { AssistantChat } from "@/components/AssistantChat";
import { PageHeader } from "@/components/ui";

export default function AssistantPage() {
  return (
    <>
      <PageHeader title="Assistant">Ask about your connected apps or give Gmail a task. Manage chat access in Gmail Security.</PageHeader>
      <AssistantChat />
    </>
  );
}
