import { useQuery } from '@tanstack/react-query';
import { listFirmProfiles } from '@/features/project-import/api/projectImportIpc';
import { queryKeys } from '@/shared/query/queryClient';

export function useFirmProfilesQuery() {
  return useQuery({
    queryKey: queryKeys.projectImport.profiles(),
    queryFn: listFirmProfiles,
  });
}
