# Signing the Windows download with SignPath

Free code signing for open-source projects, from [SignPath Foundation](https://signpath.org). With it, Windows
shows a known publisher instead of "Unknown publisher". SmartScreen's "Windows protected your PC" warning fades as
more people download signed releases.

## Once

1. Turn on two-factor sign-in on GitHub. SignPath requires it for everyone in the project, on GitHub and on
   SignPath.
2. Apply at <https://signpath.org/apply>. They check for an open-source license (MIT, in LICENSE), releases built by
   GitHub Actions, and a "Code signing policy" section in the main README: add one first, saying who commits,
   reviews and approves, and that only GitHub Actions builds are signed.
3. When they approve it, on SignPath:
   - Name the project `JobTracker` and the signing policy `release-signing`. Other names work too; then
     set the `SIGNPATH_PROJECT_SLUG` and `SIGNPATH_POLICY_SLUG` variables below.
   - Add the GitHub.com trusted build system to the project, and install the SignPath GitHub App on this repository.
   - Set the artifact configuration from [artifact-configuration.xml](artifact-configuration.xml).
   - Make yourself the approver of the signing policy.
   - Create an API token for GitHub Actions to submit signing requests with.
4. In this repository on GitHub, under **Settings → Secrets and variables → Actions**:
   - Secret `SIGNPATH_API_TOKEN`: the API token.
   - Variable `SIGNPATH_ORGANIZATION_ID`: your organization id on SignPath. The release starts signing once
     this is set.

## Each release

Push the tag as usual. The Windows build sends JobTracker.exe to SignPath and waits up to an hour. Approve the
signing request on SignPath (you get an email). The release is then published with the signed program. If no
one approves it in time, the Windows build fails and the release is published without the Windows download;
re-run the failed Windows job to sign it and add it to the same release.
