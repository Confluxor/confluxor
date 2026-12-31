import { useState } from 'react';
import { workspacePath } from '../api';
import { createScope, DataScope } from '../session';
import { CreateProject } from './projects';

// The same creation form as the engineering workspace, offered before engineering execution is set up.
export function FirstProject({ secret, lifetime, workspace, principal, administrator, personalCreationAllowed, expired, created }: {
  secret: string; lifetime: AbortSignal; workspace: string; principal: string; administrator: boolean;
  personalCreationAllowed: boolean; expired: () => void; created: () => void;
}) {
  const [boundary] = useState(() => createScope(secret, workspace, expired, lifetime));
  return <DataScope scope={boundary.scope}><CreateProject path={workspacePath(workspace) + '/projects'} workspace={workspace}
    principal={principal} personalCreationAllowed={personalCreationAllowed} administrator={administrator}
    enabled membershipError={null} onCreated={created}/></DataScope>;
}
