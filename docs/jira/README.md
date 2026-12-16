# Jira backlog for the team

`cloneebay-backlog.csv` has the project backlog: one **Epic** for each requirement group, one **Story** for each
requirement (status Done), and **Tasks** for the open work (status To Do).

## Import (Jira Cloud)
1. Create a project: **Scrum**, company-managed (or team-managed).
2. Add the team members (Project settings > Access), and give each member a role.
3. Go to **Filters > Import issues** (or Settings > System > External system import > CSV) and choose the file.
4. Map the columns:
   - `Issue Id` → Issue Id, `Parent` → Parent (this links each story to its epic)
   - `Issue Type`, `Summary`, `Description`, `Priority`, `Labels`, `Status` → the fields with the same names
5. Map the values of `Status` to your workflow (To Do, In Progress, Done). Start the import.
6. Make a sprint from the To Do tasks and give each task an assignee.

Keep the board up to date: move a card when the work starts and when it is merged.
Put the Jira key (for example `CE-12`) in the commit message, so Jira shows the commits.
