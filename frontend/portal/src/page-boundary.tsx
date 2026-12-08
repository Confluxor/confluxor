import { Component, type ReactNode } from 'react';
import { Feedback } from './ui';

type Props = { children: ReactNode; resetKey: string };
type State = { failed: boolean; resetKey: string };
export class PageBoundary extends Component<Props, State> {
  state = { failed: false, resetKey: this.props.resetKey };
  static getDerivedStateFromProps(props: Props, state: State) {
    return props.resetKey === state.resetKey ? null : { failed: false, resetKey: props.resetKey };
  }
  static getDerivedStateFromError() { return { failed: true }; }

  render() {
    if (!this.state.failed) return this.props.children;
    return <>
      <Feedback error={new Error('This page could not safely display the response. Reload its evidence or choose another view.')}/>
      <button type="button" onClick={() => this.setState({ failed: false })}>Reload page evidence</button>
    </>;
  }
}
