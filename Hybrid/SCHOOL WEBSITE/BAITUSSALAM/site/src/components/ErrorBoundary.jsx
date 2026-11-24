import { Component } from 'react'
import { Link } from 'react-router-dom'

export default class ErrorBoundary extends Component {
  constructor(props) {
    super(props)
    this.state = { error: null }
  }

  static getDerivedStateFromError() {
    return { error: true }
  }

  componentDidUpdate(prevProps) {
    if (prevProps.resetKey !== this.props.resetKey && this.state.error) {
      this.setState({ error: null })
    }
  }

  render() {
    if (!this.state.error) return this.props.children
    return (
      <section className="page-pad">
        <div className="container">
          <h1 className="page-title">{this.props.title}</h1>
          {this.props.lead ? <p className="lead">{this.props.lead}</p> : null}
          <Link to="/" className="btn-outline">{this.props.homeLabel}</Link>
        </div>
      </section>
    )
  }
}
