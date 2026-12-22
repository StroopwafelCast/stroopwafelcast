# People

Each person in the house gets their own account. Each account has its own watch history, resume points, favourites,
playlists and subtitle choices.

## Accounts

- You create the first account when StroopwafelCast starts for the first time. This account is an administrator.
- To add a person, go to Administration → **Users** → **Add user**. Enter a username and a password, and give them to the
  person.
- Administrators can also rename people, make them administrator, reset a password, give them a picture, and remove them.
  If you remove a person, you also remove their history.
- To choose what a person can see, select **Edit** and use the checkboxes under **Access**: the libraries, Live TV and
  Radio. The person does not see what you clear. **All libraries** also includes libraries that you add later. Live TV
  includes the recordings. Administrators always have access to everything.
- To hide movies and shows for older people, choose an **Age limit** in the same dialog. For titles without a rating,
  choose **Hide** or **Show**. The age limit does not apply to music, live TV, recordings and radio. If live TV is not
  suitable for a child, clear **Live TV**.
- The page of a movie or show has its age rating beside the year. To give it another age, open its page and select **⋯** → **Age rating…**. This also helps with home videos,
  because they have no rating.
- Each person can change their own name and picture in the menu under their name → **Profile…**. They can change their
  password in **Change password…**. A new password signs out their other devices.
- A password must have a minimum of 12 characters, and must not be the username. It must not be a very common password
  ("That password is too common. Choose another.").
- If StroopwafelCast is on the internet, administrators sign in at home. Administration → **Sign-in** shows failed
  sign-ins, and accounts that are paused after wrong passwords. See
  [What works only at home](away-from-home.md#what-works-only-at-home).
- Only administrators have Administration (libraries, people, live TV, radio, the recorder). Only they can correct the
  match of a movie or edit collections. Everyone can watch, listen and record what they have
  access to.

## Bringing your history from Jellyfin, Emby or Plex

Administration → **Import** copies the watch history of each person from another media server. It copies the played state,
the play count, the last played date, the resume point and the favourites. It does not change your libraries, posters and
collections in StroopwafelCast.

1. Choose **Jellyfin or Emby** (sign in with an account there) or **Plex** (**Sign in with Plex**).
2. Choose an account here for each person there. StroopwafelCast matches people by name. You can also choose
   **New account…** or skip a person.
3. Look at the **Preview**. It shows what the import will add for each person, and what has no match. At this point,
   StroopwafelCast has not changed anything.
4. Select **Import**.

The import works best when StroopwafelCast has the same media folders as the other server. It adds to the history that is
already here and removes nothing. You can import again later.

If you sign in to Jellyfin or Emby as an administrator, you can import everyone. With another account, you can import only
yourself.
