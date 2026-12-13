import { createBrowserRouter, type RouteObject } from 'react-router'
import { Layout } from './components/Layout'
import { FrontPage, GeoPage, MethodPage, NotFoundPage, SearchPage, WorldPage } from './pages/pages'
import { StoryPage } from './pages/StoryPage'

// Same URLs as the Node app, so existing links keep working.
export const routes: RouteObject[] = [
  {
    element: <Layout />,
    children: [
      { index: true, element: <FrontPage /> },
      { path: 'story/:id', element: <StoryPage /> },
      { path: 'world', element: <WorldPage /> },
      { path: 'geo/:code', element: <GeoPage /> },
      { path: 'search', element: <SearchPage /> },
      { path: 'method', element: <MethodPage /> },
      { path: '*', element: <NotFoundPage /> },
    ],
  },
]

export const createRouter = () => createBrowserRouter(routes)
