import '@fontsource/inter/400.css';
import '@fontsource/inter/500.css';
import '@fontsource/inter/600.css';
import '@fontsource/inter/700.css';
import '@fontsource/inter/800.css';
import { CssBaseline, ThemeProvider } from '@mui/material';
import React, { lazy, Suspense } from 'react';
import { makeStyles } from 'tss-react/mui';
import { Toaster } from 'react-hot-toast';
import { BrowserRouter, Route, Switch } from 'react-router-dom';
import UserInteractionListener from './features/media/components/UserInteractionListener';
import theme from './theme';

const RecordingRoute = lazy(() => import('./routes/RecordingRoute'));
const EquipmentRoute = lazy(() => import('./routes/EquipmentRoute'));
const HrmMeetingRoute = lazy(() => import('./routes/HrmMeetingRoute'));
// Everything that is not a call opened from another application: kept out of the first download, so that a call
// placed from GOS HRM fetches only what a call needs.
const SiteRoutes = lazy(() => import('./routes/SiteRoutes'));

const useStyles = makeStyles()((theme) => ({
   toast: {
      backgroundColor: theme.palette.background.paper,
      color: theme.palette.text.primary,
   },
}));

function App() {
   return (
      <ThemeProvider theme={theme}>
         <MaterialUiToaster />
         <UserInteractionListener />
         <CssBaseline />
         <BrowserRouter>
            <Suspense fallback={null}>
            <Switch>
               <Route path="/hrm/embed/:id" exact component={HrmMeetingRoute} />
               <Route path="/hrm/:id" exact component={HrmMeetingRoute} />
               <Route path="/c/:id/as-equipment" exact component={EquipmentRoute} />
               {/* opened by the recorder service, it joins with its own token */}
               <Route path="/c/:id/recording" exact component={RecordingRoute} />
               <Route path="/">
                  <SiteRoutes />
               </Route>
            </Switch>
            </Suspense>
         </BrowserRouter>
      </ThemeProvider>
   );
}

function MaterialUiToaster() {
   const { classes } = useStyles();

   return <Toaster position="top-center" toastOptions={{ className: classes.toast }} />;
}

export default App;
