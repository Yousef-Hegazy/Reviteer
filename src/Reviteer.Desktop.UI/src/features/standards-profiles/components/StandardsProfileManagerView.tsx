import { useStandardsProfilesQuery } from '@/features/standards-profiles/api/useStandardsQueries';
import { NewProfileDialog } from '@/features/standards-profiles/components/NewProfileDialog';
import { PdfRuleReviewSheet } from '@/features/standards-profiles/components/PdfRuleReviewSheet';
import { ProfileRail } from '@/features/standards-profiles/components/ProfileRail';
import { StandardsEditor } from '@/features/standards-profiles/components/StandardsEditor';
import { useStandardsStore } from '@/features/standards-profiles/store/useStandardsStore';
import { Skeleton } from '@/shared/ui/skeleton';

export function StandardsProfileManagerView() {
  const { data: profiles = [], isLoading } = useStandardsProfilesQuery();
  const selectedProfileId = useStandardsStore((s) => s.selectedProfileId);

  if (isLoading && profiles.length === 0) {
    return (
      <div className="flex min-h-0 flex-1 gap-6 p-6">
        <Skeleton className="h-full w-[260px]" />
        <Skeleton className="h-full flex-1" />
      </div>
    );
  }

  const activeItem =
    profiles.find((p) => p.id === selectedProfileId) ?? profiles[0];

  if (!activeItem) {
    return null;
  }

  return (
    <div
      data-testid="standards-view"
      className="flex min-h-0 flex-1 overflow-hidden bg-background"
    >
      <ProfileRail profiles={profiles} />
      <StandardsEditor
        key={activeItem.id}
        item={activeItem}
        fallbackProfileId={profiles[0]?.id ?? ''}
      />
      <NewProfileDialog profiles={profiles} />
      <PdfRuleReviewSheet />
    </div>
  );
}
