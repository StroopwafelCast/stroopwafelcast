import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { useRouter } from "@tanstack/react-router"
import { toast } from "sonner"
import {
  $api,
  ApiError,
  fetchClient,
  unwrap,
  type UserAccount,
} from "@/api/client"
import { meQuery, setupStatusQuery } from "@/api/session"
import {
  EVERYTHING,
  UserAccessFields,
} from "@/components/admin/user-access-fields"
import { Icon } from "@/components/icon"
import { UserAvatar, userImageUrl } from "@/components/user-avatar"
import { PictureField, savePicture } from "@/components/user-picture-field"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatDate, formatRelative } from "@/lib/format"
import {
  AddUserIcon,
  DeleteIcon,
  EditIcon,
  LogoutIcon,
  MoreIcon,
  PasswordIcon,
  TwoFactorIcon,
  UnlinkIcon,
} from "@/lib/icons"
import { useMe } from "@/lib/use-me"

export const usersQuery = () => $api.queryOptions("get", "/api/users")

type Target = { user: UserAccount; open: boolean } | null
const close = (target: Target): Target => target && { ...target, open: false }

/** Administration → Users: who can sign in, who's an admin. Passwords are set here and told to the person. */
export function UsersPanel() {
  const me = useMe()
  const queryClient = useQueryClient()
  const users = $api.useQuery("get", "/api/users")
  const [adding, setAdding] = useState(false)
  // Who a dialog is about stays while it closes, so its title doesn't change during the exit animation.
  const [editing, setEditing] = useState<Target>(null)
  const [resetting, setResetting] = useState<Target>(null)
  const [removing, setRemoving] = useState<Target>(null)

  const [unprotecting, setUnprotecting] = useState<Target>(null)
  const [signingOut, setSigningOut] = useState<Target>(null)
  const turnOff = useMutation({
    mutationFn: (user: UserAccount) =>
      unwrap(
        fetchClient.DELETE("/api/users/{id}/two-factor", {
          params: { path: { id: user.id } },
        })
      ),
    onSuccess: (_, user) => {
      toast.success(`Two-factor authentication is off for ${user.displayName}`)
      return queryClient.invalidateQueries(usersQuery())
    },
    onError: (error) => toast.error(error.message),
    onSettled: () => setUnprotecting(close),
  })

  const unlink = useMutation({
    mutationFn: (user: UserAccount) =>
      unwrap(
        fetchClient.DELETE("/api/users/{id}/provider", {
          params: { path: { id: user.id } },
        })
      ),
    onSuccess: (_, user) => {
      toast.success(`${user.displayName} is unlinked and signed out`)
      return queryClient.invalidateQueries(usersQuery())
    },
    onError: (error) => toast.error(error.message),
  })

  const signOut = useMutation({
    mutationFn: (user: UserAccount) =>
      unwrap(
        fetchClient.DELETE("/api/users/{id}/devices", {
          params: { path: { id: user.id } },
        })
      ),
    onSuccess: (_, user) =>
      toast.success(
        user.id === me.id
          ? "Your other devices are signed out"
          : `${user.displayName} is signed out everywhere`
      ),
    onError: (error) => toast.error(error.message),
    onSettled: () => setSigningOut(close),
  })

  const remove = useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.DELETE("/api/users/{id}", { params: { path: { id } } })
      ),
    onSuccess: () => queryClient.invalidateQueries(usersQuery()),
  })

  return (
    <section className="flex flex-col gap-2 p-4">
      <div className="flex items-center justify-between gap-2">
        <p className="text-xs text-muted-foreground">
          Everyone who can sign in. Each person has their own watch history,
          favourites and Continue watching.
        </p>
        <Button size="sm" onClick={() => setAdding(true)}>
          <Icon icon={AddUserIcon} data-icon="inline-start" />
          Add user
        </Button>
      </div>
      <div className="rounded-md border">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Name</TableHead>
              <TableHead>Role</TableHead>
              <TableHead>Added</TableHead>
              <TableHead>Last signed in</TableHead>
              <TableHead className="w-10" />
            </TableRow>
          </TableHeader>
          <TableBody>
            {users.isPending && (
              <TableRow>
                <TableCell colSpan={5}>
                  <Skeleton className="h-4 w-full" />
                </TableCell>
              </TableRow>
            )}
            {users.data?.map((u) => (
              <TableRow key={u.id} data-testid={`user-${u.username}`}>
                <TableCell className="py-0.5 font-medium">
                  <span className="flex items-center gap-2">
                    <UserAvatar user={u} />
                    {u.displayName}
                    {u.displayName !== u.username && (
                      <span className="font-normal text-muted-foreground">
                        {u.username}
                      </span>
                    )}
                    {u.id === me.id && (
                      <span className="font-normal text-muted-foreground">
                        (you)
                      </span>
                    )}
                  </span>
                </TableCell>
                <TableCell>
                  <span className="flex items-center gap-1">
                    {u.isAdmin ? (
                      <Badge variant="secondary">Administrator</Badge>
                    ) : (
                      <span className="text-muted-foreground">User</span>
                    )}
                    {u.twoFactor && (
                      <Badge
                        variant="outline"
                        title="Two-factor authentication"
                      >
                        2FA
                      </Badge>
                    )}
                    {u.linkedAs && (
                      <Badge
                        variant="outline"
                        title={`Signs in through the provider as ${u.linkedAs}`}
                      >
                        Linked
                      </Badge>
                    )}
                    {!u.hasPassword && (
                      <Badge variant="outline">No password</Badge>
                    )}
                  </span>
                </TableCell>
                <TableCell className="text-muted-foreground">
                  {formatDate(u.createdAt)}
                </TableCell>
                <TableCell className="text-muted-foreground">
                  {u.lastLoginAt ? formatRelative(u.lastLoginAt) : "Never"}
                </TableCell>
                <TableCell className="py-0.5 text-right">
                  <DropdownMenu>
                    <DropdownMenuTrigger
                      render={
                        <Button
                          variant="ghost"
                          size="icon-sm"
                          aria-label={`Actions for ${u.displayName}`}
                        />
                      }
                    >
                      <Icon icon={MoreIcon} />
                    </DropdownMenuTrigger>
                    <DropdownMenuContent align="end" className="w-52">
                      <DropdownMenuItem
                        onClick={() => setEditing({ user: u, open: true })}
                      >
                        <Icon icon={EditIcon} />
                        Edit
                      </DropdownMenuItem>
                      <DropdownMenuItem
                        onClick={() => setResetting({ user: u, open: true })}
                      >
                        <Icon icon={PasswordIcon} />
                        {u.hasPassword ? "Reset password…" : "Set password…"}
                      </DropdownMenuItem>
                      <DropdownMenuItem
                        onClick={() => setSigningOut({ user: u, open: true })}
                      >
                        <Icon icon={LogoutIcon} />
                        {u.id === me.id
                          ? "Sign out other devices…"
                          : "Sign out everywhere…"}
                      </DropdownMenuItem>
                      {u.linkedAs && (
                        <DropdownMenuItem onClick={() => unlink.mutate(u)}>
                          <Icon icon={UnlinkIcon} />
                          Unlink from the provider
                        </DropdownMenuItem>
                      )}
                      {u.twoFactor && u.id !== me.id && (
                        <DropdownMenuItem
                          onClick={() =>
                            setUnprotecting({ user: u, open: true })
                          }
                        >
                          <Icon icon={TwoFactorIcon} />
                          Turn off 2FA…
                        </DropdownMenuItem>
                      )}
                      {u.id !== me.id && (
                        <>
                          <DropdownMenuSeparator />
                          <DropdownMenuItem
                            variant="destructive"
                            onClick={() => setRemoving({ user: u, open: true })}
                          >
                            <Icon icon={DeleteIcon} />
                            Remove
                          </DropdownMenuItem>
                        </>
                      )}
                    </DropdownMenuContent>
                  </DropdownMenu>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>

      <UserDialog
        open={adding}
        onOpenChange={setAdding}
        onSaved={(user) => {
          setAdding(false)
          toast.success(`Added ${user.displayName}`)
        }}
      />
      <UserDialog
        open={!!editing?.open}
        onOpenChange={(open) => !open && setEditing(close)}
        user={editing?.user}
        onSaved={(user) => {
          setEditing(close)
          toast.success(`Saved ${user.displayName}`)
        }}
      />
      <ResetPasswordDialog
        open={!!resetting?.open}
        user={resetting?.user ?? null}
        onOpenChange={(open) => !open && setResetting(close)}
      />

      <AlertDialog
        open={!!removing?.open}
        onOpenChange={(open) =>
          !open && !remove.isPending && setRemoving(close)
        }
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              Remove {removing?.user.displayName}?
            </AlertDialogTitle>
            <AlertDialogDescription>
              They can&apos;t sign in any more, and their watch history, resume
              points and favourites go too.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={remove.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={() => {
                if (!removing) return
                const user = removing.user
                remove.mutate(user.id, {
                  onSuccess: () => toast.success(`Removed ${user.displayName}`),
                  onError: () =>
                    toast.error(`Couldn't remove ${user.displayName}`),
                  onSettled: () => setRemoving(close),
                })
              }}
            >
              {remove.isPending && <Spinner data-icon="inline-start" />}
              Remove
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog
        open={!!unprotecting?.open}
        onOpenChange={(open) =>
          !open && !turnOff.isPending && setUnprotecting(close)
        }
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              Turn off 2FA for {unprotecting?.user.displayName}?
            </AlertDialogTitle>
            <AlertDialogDescription>
              They sign in with only their password until they set it up again.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={turnOff.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={turnOff.isPending}
              onClick={() => unprotecting && turnOff.mutate(unprotecting.user)}
            >
              {turnOff.isPending && <Spinner data-icon="inline-start" />}
              Turn off
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <AlertDialog
        open={!!signingOut?.open}
        onOpenChange={(open) =>
          !open && !signOut.isPending && setSigningOut(close)
        }
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {signingOut?.user.id === me.id
                ? "Sign out your other devices?"
                : `Sign ${signingOut?.user.displayName} out everywhere?`}
            </AlertDialogTitle>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={signOut.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={signOut.isPending}
              onClick={() => signingOut && signOut.mutate(signingOut.user)}
            >
              {signOut.isPending && <Spinner data-icon="inline-start" />}
              Sign out
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}

/**
 * Add a user (username, display name, password, admin) or edit one (no password). Also opened by the import for a new
 * account.
 */
export function UserDialog({
  open,
  onOpenChange,
  user,
  initialName,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  user?: UserAccount
  initialName?: string
  onSaved: (user: UserAccount) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>
            {user ? `Edit ${user.displayName}` : "Add user"}
          </DialogTitle>
          {!user && (
            <DialogDescription>
              Tell them the username and password; they can change the password
              themselves after signing in.
            </DialogDescription>
          )}
        </DialogHeader>
        {open && (
          <UserForm user={user} initialName={initialName} onSaved={onSaved} />
        )}
      </DialogContent>
    </Dialog>
  )
}

function UserForm({
  user,
  initialName,
  onSaved,
}: {
  user?: UserAccount
  initialName?: string
  onSaved: (user: UserAccount) => void
}) {
  const id = useId()
  const me = useMe()
  const router = useRouter()
  const queryClient = useQueryClient()
  const [username, setUsername] = useState(user?.username ?? initialName ?? "")
  // null: the same as the username (so renaming one renames the other), until a name of its own is typed.
  const [ownDisplayName, setOwnDisplayName] = useState<string | null>(
    user && user.displayName !== user.username ? user.displayName : null
  )
  const displayName = ownDisplayName ?? username
  const [password, setPassword] = useState("")
  const provider = useQuery(setupStatusQuery).data?.provider
  const [isAdmin, setIsAdmin] = useState(user?.isAdmin ?? false)
  const [access, setAccess] = useState(user?.access ?? EVERYTHING)
  // A new file, null (taken away) or undefined (unchanged).
  const [picture, setPicture] = useState<File | null | undefined>(undefined)

  const save = useMutation({
    mutationFn: async () => {
      const saved = user
        ? await unwrap(
            fetchClient.PUT("/api/users/{id}", {
              params: { path: { id: user.id } },
              body: { username, displayName, isAdmin, access },
            })
          )
        : await unwrap(
            fetchClient.POST("/api/users", {
              body: {
                username,
                displayName,
                password: password || null,
                isAdmin,
                access,
              },
            })
          )
      try {
        return await savePicture(
          saved,
          picture,
          `/api/users/${saved.id}/image`,
          () =>
            unwrap(
              fetchClient.DELETE("/api/users/{id}/image", {
                params: { path: { id: saved.id } },
              })
            )
        )
      } catch (e) {
        // A new account is there either way: say what happened to the picture rather than offering to add it again.
        if (user) throw e
        toast.error(
          `Added ${saved.displayName}, but not the picture: ${e instanceof Error ? e.message : e}`
        )
        return saved
      }
    },
    onSuccess: async (saved) => {
      await queryClient.invalidateQueries(usersQuery())
      if (saved.id === me.id) {
        await queryClient.invalidateQueries({ queryKey: meQuery.queryKey })
        void router.invalidate()
      }
      onSaved(saved)
    },
  })
  const error = save.error instanceof ApiError ? save.error : null
  const pictureError =
    save.error && !(save.error instanceof ApiError) ? save.error.message : null

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <PictureField
          name={displayName}
          current={user && userImageUrl(user)}
          picture={picture}
          onPicture={setPicture}
          error={pictureError}
        />
        <Field data-invalid={!!error?.fieldError("username") || undefined}>
          <FieldLabel htmlFor={`${id}-name`}>Username</FieldLabel>
          <Input
            id={`${id}-name`}
            value={username}
            onChange={(e) => setUsername(e.target.value)}
            autoComplete="off"
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            required
          />
          <FieldError>{error?.fieldError("username")}</FieldError>
        </Field>
        <Field data-invalid={!!error?.fieldError("displayName") || undefined}>
          <FieldLabel htmlFor={`${id}-display`}>Display name</FieldLabel>
          <Input
            id={`${id}-display`}
            value={displayName}
            onChange={(e) => setOwnDisplayName(e.target.value)}
            autoComplete="off"
            maxLength={64}
          />
          <FieldError>{error?.fieldError("displayName")}</FieldError>
        </Field>
        {!user && (
          <Field data-invalid={!!error?.fieldError("password") || undefined}>
            <FieldLabel htmlFor={`${id}-password`}>Password</FieldLabel>
            <Input
              id={`${id}-password`}
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="new-password"
              required={!provider || isAdmin}
            />
            <FieldDescription>
              At least 12 characters.
              {provider &&
                !isAdmin &&
                ` Empty: they sign in with ${provider}, with this username.`}
            </FieldDescription>
            <FieldError>{error?.fieldError("password")}</FieldError>
          </Field>
        )}
        <Field
          orientation="horizontal"
          data-invalid={!!error?.fieldError("isAdmin") || undefined}
        >
          <Switch
            id={`${id}-admin`}
            checked={isAdmin}
            onCheckedChange={setIsAdmin}
            disabled={user?.id === me.id}
          />
          <FieldLabel htmlFor={`${id}-admin`} className="font-normal">
            Administrator
          </FieldLabel>
        </Field>
        <FieldError>{error?.fieldError("isAdmin")}</FieldError>
        {/* Administrators have everything. */}
        {!isAdmin && <UserAccessFields value={access} onChange={setAccess} />}
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex items-center justify-end gap-2">
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            {user ? "Save" : "Add"}
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

function ResetPasswordDialog({
  open,
  user,
  onOpenChange,
}: {
  open: boolean
  user: UserAccount | null
  onOpenChange: (open: boolean) => void
}) {
  const id = useId()
  const [password, setPassword] = useState("")
  const save = useMutation({
    mutationFn: (target: UserAccount) =>
      unwrap(
        fetchClient.PUT("/api/users/{id}/password", {
          params: { path: { id: target.id } },
          body: { password },
        })
      ),
    onSuccess: (_, target) => {
      toast.success(`New password set for ${target.displayName}`)
      setPassword("")
      onOpenChange(false)
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <Dialog
      open={open}
      onOpenChange={(open) => {
        if (!open) {
          setPassword("")
          save.reset()
        }
        onOpenChange(open)
      }}
    >
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>Reset password for {user?.displayName}</DialogTitle>
          <DialogDescription>
            They&apos;re signed out everywhere and sign in with the new one.
          </DialogDescription>
        </DialogHeader>
        <form
          onSubmit={(e) => {
            e.preventDefault()
            if (user) save.mutate(user)
          }}
        >
          <FieldGroup className="gap-4">
            <Field data-invalid={!!error?.fieldError("password") || undefined}>
              <FieldLabel htmlFor={`${id}-password`}>New password</FieldLabel>
              <Input
                id={`${id}-password`}
                type="password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                autoComplete="new-password"
                required
              />
              <FieldError>{error?.fieldError("password")}</FieldError>
            </Field>
            {error && !error.problem?.errors && (
              <FieldError>{error.message}</FieldError>
            )}
            <div className="flex items-center justify-end gap-2">
              <DialogClose render={<Button type="button" variant="ghost" />}>
                Cancel
              </DialogClose>
              <Button type="submit" disabled={save.isPending}>
                {save.isPending && <Spinner data-icon="inline-start" />}
                Set password
              </Button>
            </div>
          </FieldGroup>
        </form>
      </DialogContent>
    </Dialog>
  )
}
