import React from 'react';
import { Route, Switch } from 'react-router-dom';
import RequireAuth from '../features/auth/components/RequireAuth';
import AxiosAuth from '../features/auth/components/AxiosAuth';
import StriveAuthProvider from '../features/auth/components/StriveAuthProvider';
import { isGbedu } from '../brand-id';
import LandingGate from '../features/gbedu/LandingGate';
import CreatorPublicPage from 'src/features/creator/components/CreatorPublicPage';
import CreatorsPage from 'src/features/creators/CreatorsPage';
import MatchesPage from 'src/features/matches/MatchesPage';
import NoticePage from 'src/features/social/NoticePage';
import ReelsPage from 'src/features/videos/components/ReelsPage';
import WatchVideoPage from 'src/features/videos/components/WatchVideoPage';
import SessionPage from '../features/sessions/components/SessionPage';
import SharedRecordingRoute from './SharedRecordingRoute';
import RedirectToConference from '../RedirectToConference';
import AuthenticatedRoutes from './AuthenticatedRoutes';

/** The GOS Meet site itself: signed-in pages and the pages anybody can open. */
export default function SiteRoutes() {
   return (
      <StriveAuthProvider>
         {/* the pages that anybody can open call the API as the person who is signed in */}
         <AxiosAuth />
         <Switch>
            {/* the silent renew iframe, the provider processes the callback */}
            <Route path="/authentication/silent_callback" render={() => null} />
            {/* viewable without signing in if the recording is shared with everybody */}
            <Route path="/r/:token" component={SharedRecordingRoute} />
            {/* the page of a paid session: everybody can read it, paying needs a sign in */}
            <Route path="/s/:sessionId" component={SessionPage} />
            {/* the page of a creator: their name and what they have on, one link to share */}
            <Route path="/u/:creatorId" component={CreatorPublicPage} />
            {/* one video: it plays for everybody, the creator may be signed in to see their own */}
            <Route path="/v/:videoId" component={WatchVideoPage} />
            {/* the videos one after the other, full screen; with an id it starts with that video */}
            <Route path="/reels/:videoId?" component={ReelsPage} />
            {/* creators for fans to find and follow */}
            <Route path="/creators" exact component={CreatorsPage} />
            {/* Arena: the matches that are on or coming */}
            <Route path="/matches" exact component={MatchesPage} />
            {/* the links in the mails to followers: confirm the address, stop the mail */}
            <Route path="/n/:action/:token" component={NoticePage} />
            {/* Gbedu: a welcome page with sign up and sign in for visitors */}
            {isGbedu && <Route exact path="/" component={LandingGate} />}
            <Route>
               <RequireAuth>
                  <AuthenticatedRoutes />
                  <RedirectToConference />
               </RequireAuth>
            </Route>
         </Switch>
      </StriveAuthProvider>
   );
}
