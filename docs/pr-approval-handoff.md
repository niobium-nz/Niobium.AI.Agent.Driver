# PR review and approval

## Feature changes

1. Push a feature branch. Verify the build, local tests, coverage, test deployment, candidate integration tests and the independent integration tests from the current `main` commit. Record the run URL and feature SHA.
2. After verification, the branch author opens or updates a ready PR into `main`. Request `niobium-nz` for review, or `5he11` when `niobium-nz` authored the PR. Verify the reviewer assignment. A reviewer counting toward the protected approval must have the required repository permission. At setup, GitHub reported write access for `5he11` on Invoicing and read access on Driver. Grant the corresponding Driver access before relying on that reviewer.
3. Check the native Codex code and security review receipt for the current head. Monitor review submissions, inline threads and conversation comments. Fix findings and rerun the pipeline after a push.
4. If the current head has no qualifying formal approval, explicitly invoke a separate `pr_approver` session. Give it the PR URL, exact head and base SHAs, diff, workflow evidence, native receipts and outstanding findings. Request an independent decision. The reviewer verifies its GitHub identity and repository permission, inspects the change and test evidence, and submits `APPROVE` or `REQUEST_CHANGES` on that commit. The implementation session checks the decision, author and SHA reported by GitHub.
5. Resolve threads. Verify one valid current-head approval, successful required checks and test deployment, current main ancestry, and equality of the tested and proposed merge trees. Squash merge with the expected head SHA. A changed head goes through review and verification again.
6. Monitor the merged commit's production deployment, GET-only verification and any applicable package publication to completion. Investigate failures through the same feature and PR process.

After acquiring the production deployment lock, verify the merge commit is still on `main`. A superseded run skips deployment and points to the current commit's production run.

## Repository settings

Import the [main ruleset](../.github/rulesets/main.json) in Driver’s repository settings after the first reviewed installation. The reference requires linear history and squash merges, prevents branch deletion and force pushes, blocks all code-quality severities with AI findings set to none, and requires at least 80% coverage with a maximum drop of 10. These GitHub rules complement the CI coverage gate. [Invoicing’s published ruleset](https://github.com/niobium-nz/Niobium.Invoicing/rules/26202562)

Protect `main` with PR-only changes, one approval, stale approval dismissal, conversation resolution, up-to-date branches, required deployment to `test`, and the `Deploy test and run integration` check from GitHub Actions. This check runs after the candidate and independent jobs and requires both jobs and the trusted health step to succeed. Keep the bypass list empty. The reference leaves signed commits optional. In Actions settings, disable **Allow GitHub Actions to create and approve pull requests**. The trusted controller also publishes `Test deployment verified` when the candidate workflow matches the definition on `main` and the independent deployed check passes. A separate eligible reviewer makes the approval decision.

For this repository, enable native code review for **All PRs** on **every push** and security review for **All PRs** **whenever code review runs**. Verify the settings by observing the first review receipt on the actual PR head. A GitHub reviewer request assigns a reviewer. The implementation session is responsible for invoking the approver and verifying the formal decision. [Codex code review settings](https://chatgpt.com/settings/code-review)

## First installation

The readiness controller runs from the immutable commit on `main`. It authenticates the feature pipeline and checks that a separate runner actually executed the reviewed harness from that same commit. Driver's initial `main` contains only the license and ignore file. The first candidate therefore cannot produce the trusted status. An administrator must authorize installation of the independently reviewed controller and harness using the candidate test evidence and formal approval. Record that decision, apply the full protections and verify the trusted check on a subsequent feature commit. Protected pipeline changes likewise require reviewed activation. A skipped trusted step cannot establish deployment verification.

[Invoicing approval handoff at the source revision](https://github.com/niobium-nz/Niobium.Invoicing/blob/0b4ffa7a7c6d255e7d3f0db7553cc87a807959a9/docs/pr-approval-handoff.md)

## Deployment workflow changes

For a change to the deployment workflow or a file it authenticates, review the current candidate's successful build, required deployment job, deployed test results and independent deployed check from `main`. If the trusted definition differs, stage the exact reviewed successor through a separate policy PR whose authenticated pipeline files match `main`. The policy PR and the workflow PR each require their own current-head review, required checks and deployed evidence.

### TEST health workflow transition

The staged policy pins the current and successor Git blob IDs for `.github/workflows/azure-deploy.yml`. The successor is the version independently reviewed on PR #8 at `92a11bb97ee1738db61f3912cb601c86087ad9ed`. The controller still checks the remaining pipeline files and requires successful deployment and an independent run of the harness pinned to `main`. The stage ends as soon as `main` adopts the successor. [TEST run](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46370555357) · [Workflow approval](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/8#pullrequestreview-6108112371)

1. Before pushing the policy branch, confirm the approved TEST window, default-off execution settings, and the exact deployment to restore if verification fails. The feature push deploys to TEST using the current scaffold workflow.
2. Before either merge, have the repository administrator verify that the `prod` GitHub environment will hold the deployment job before Azure login. Use an approved required-reviewer protection with administrator bypass disabled. Confirm the approved reviewer, review the rollback for the hold, and check for any other pending production releases before proceeding. Both merges schedule the existing production workflow.
3. Deliver the policy PR through the normal process. Require a successful TEST deployment, independent runner, `Test deployment verified` and independent approval at the exact head. Confirm the production job waits for review, then cancel that held run. Verify the production deployment stayed at the recorded baseline.
4. Update PR #8 from the new `main`. Verify the successor blob is unchanged and remove the temporary pin and its tests in the same PR. The controller running from `main` still has the pin for this PR's verification. Repeat TEST in `federation` mode and obtain a new exact-head independent approval. Confirm both runners' evidence and the required status before merging. Cancel the held production run and verify the production baseline again.
5. Verify `Test deployment verified` on a subsequent feature commit using the new `main` workflow. Confirm the held runs are terminal before restoring prior production protection settings. If the transition stops after the policy PR merges, remove its pin through a reviewed revert while the production hold is in place. Continue with the reviewed mandatory authentication change and `required` TEST health verification. [Owner configuration guide](live-owner-configuration.md#3-prepare-the-health-identity-and-reviewed-transition)
