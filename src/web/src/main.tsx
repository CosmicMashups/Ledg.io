import '@fontsource/ibm-plex-sans/400.css'
import '@fontsource/ibm-plex-sans/500.css'
import '@fontsource/ibm-plex-sans/600.css'
import '@fontsource/fraunces/600.css'
import '@fontsource/newsreader/400-italic.css'
import { createClient } from '@supabase/supabase-js'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router'
import { createApi } from './api/client'
import { App } from './App'
import { SessionProvider } from './auth/session'
import './index.css'
import { applyTheme, followSystemTheme } from './theme'
import { feedback } from './ui/motion'
import { Splash } from './ui/Splash'

applyTheme()
followSystemTheme()
feedback()

const root = createRoot(document.getElementById('root')!)

root.render(<Splash step="Opening Ledg.io." />)

// read when the app starts, so one build serves every environment
const config = await fetch('/config.json').then((r) => (r.ok ? r.json() : null), () => null)

if (!config?.supabaseUrl || !config?.publishableKey) {
  root.render(<p role="alert" className="p-6">Sign-in is not configured on this server. Tell your administrator.</p>)
} else {
  const supabase = createClient(config.supabaseUrl, config.publishableKey)
  root.render(
    <StrictMode>
      <SessionProvider supabase={supabase} api={createApi(supabase)}>
        <BrowserRouter>
          <App />
        </BrowserRouter>
      </SessionProvider>
    </StrictMode>,
  )
}
