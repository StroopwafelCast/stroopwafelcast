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
- Each person can change their own name and picture in the menu under their name → **Account** → **Profile**.
  They can change their password in **Password**. A new password signs out their other devices.
- Each person can turn on two-factor authentication in the same window. See
  [Two-factor authentication](#two-factor-authentication).
- A password must have a minimum of 12 characters, and must not be the username. It must not be a very common password
  ("That password is too common. Choose another.").
- If StroopwafelCast is on the internet, administrators sign in at home. Administration → **Users** →
  **Failed sign-ins** shows failed sign-ins, and accounts that are paused after wrong passwords. See
  [What works only at home](away-from-home.md#what-works-only-at-home).
- Only administrators have Administration (libraries, people, live TV, radio, the recorder). Only they can correct the
  match of a movie or edit collections. Everyone can watch, listen and record what they have
  access to.

## Two-factor authentication

With two-factor authentication, a person needs their password and a code from their phone to sign in. Any authenticator
app works, such as the Passwords app on an iPhone, Google Authenticator or Aegis.

1. Open the menu under your name → **Account** → **Two-factor** → **Set up**.
2. Enter your password.
3. Scan the QR code with the authenticator app. On the phone itself, select **Open in an authenticator app**.
4. Enter the code that the app shows, and select **Turn on**.
5. Save the recovery codes in a safe place. Each code signs you in once if you do not have your phone.

To require it, go to Administration → **Users** → **Security** → **Two-factor authentication** and choose **Administrators only** or
**All users**. People without it must then set it up in the browser before they can continue.

- A TV that signs in with a code from your phone does not ask for a second code.
- Music apps use their own app password and do not ask for a code.
- If codes never work, make sure that the clock of the server is correct.

**If a person loses their phone:** they can sign in with a recovery code. An administrator can also turn it off in
Administration → **Users** → **⋯** → **Turn off 2FA…**.

**If you are the only administrator** and also lost the recovery codes, run this command on the server. Replace `NAME`
with your username:

```bash
docker compose exec stroopwafelcast dotnet /app/StroopwafelCast.Api.dll turn-off-two-factor NAME
```

On Windows, run this in a terminal as administrator:

```
"C:\Program Files\StroopwafelCast\StroopwafelCast.Api.exe" turn-off-two-factor NAME
```

## Devices

To see where you are signed in, open the menu under your name → **Account** → **Devices**. The list shows the last address of each
device and when it was last used. Select **Sign out** to sign a device out immediately. It stays in the list under
**Signed out** for one year. If you do not know a device, sign it out and change your password.

- Administrators get a notice when someone signs in on a new device from outside your network. To get it always or never,
  go to Administration → **Users** → **Security**.
- To sign a person out on all their devices, go to Administration → **Users** → **⋯** → **Sign out everywhere…**.
- Music apps are not in the list, because they use their own app password.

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
