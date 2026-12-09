import { useState } from 'react';
import { configuration } from '../proposed';
import { Heading, Panel, Table } from '../ui';
import { keyColumns } from './data';

export function InstallationSettings() {
  return <>
    <Heading title="System settings" description="Installation configuration and its authoritative management paths."/>
    <Panel title="Set up a personal installation">
      <ol>
        <li>Register the portal and CLI with your configured identity provider. The reference deployment uses Amazon Cognito. Compatible Auth0 deployments use the same Orchestrix permissions.</li>
        <li>Configure your provider, authentication mechanism, funding, inference host, execution mechanism, operating system, hardware and deployment topology independently.</li>
        <li>Use the provider’s supported sign-in or deployment secret reference. Provider qualification and configuration activation are checked by the Worker.</li>
        <li>From the workspace chooser, verify the configured installation owner to create a personal workspace on a fresh installation. Open your workspace in User mode to start engineering work. Add members under Members &amp; access when you are ready to delegate.</li>
      </ol>
    </Panel>
    <ConfigurationSection names={configuration.map(row => row.module)}/>
  </>;
}

export function ConfigurationSection({ names }: { names: string[] }) {
  const [filter, setFilter] = useState('');
  const entries = configuration.filter(row => names.includes(row.module));
  const found = entries.filter(row => !filter || Object.values(row).some(value => value.toLowerCase().includes(filter.toLowerCase())));
  return <Panel title="Configuration availability">
    {entries.length > 1 && <div className="filters"><label>Search configuration capabilities<input type="search" value={filter}
      onChange={event => setFilter(event.target.value)}/></label></div>}
    <Table caption="Platform configuration availability" data={found}
      columns={keyColumns('capability','availability','authority','activation')}/></Panel>;
}
