import * as React from "react";
import {Badge,makeStyles,shorthands,tokens} from "@fluentui/react-components";
import { evaluateDealHealth } from "./dealHealth";
import type { PanelInputs } from "./pcfInput";
import type {RiskReason,UnavailableFact} from "./types";


interface DealHealthViewProps extends PanelInputs {
    subscribeClock: (
        listener: () => void
    ) => (() => void);
}

const statuses = {
    healthy: {
        label: "Healthy",
        color: "success",
        description: "No active risk indicators."
    },
    "at-risk": {
        label: "At Risk",
        color: "warning",
        description: "This deal needs attention."
    },
    closed: {
        label: "Closed",
        color: "informative",
        description: "Closed opportunity. No active risk."
    },
    unavailable: {
        label: "Data unavailable",
        color: "important",
        description: "Health cannot be fully evaluated."
    }
} as const;

const riskLabels: Record<RiskReason, string> = {
    "overdue-close":
        "Expected close date has passed.",

    "stale-progress":
        "No progress for more than 14 days.",

    "overdue-followup":
        "Next follow-up date has passed."
};

const factLabels: Record<UnavailableFact, string> = {
    lastProgressOn: "Last progress",
    expectedCloseDate: "Expected close date",
    nextFollowupDate: "Next follow-up date",
    stateCode: "Opportunity state",
    asOf: "Evaluation clock"
};

const useStyles = makeStyles({
    panel: {
        display: "flex",
        flexDirection: "column",
        rowGap: "16px",
        width: "100%",
        boxSizing: "border-box",
        backgroundColor:
            tokens.colorNeutralBackground1,

        ...shorthands.padding("16px"),
        ...shorthands.border(
            "1px",
            "solid",
            tokens.colorNeutralStroke1
        ),
        ...shorthands.borderRadius("8px"),

        ":focus-visible": {
            outlineStyle: "solid",
            outlineWidth: "2px",
            outlineColor: tokens.colorBrandStroke1
        }
    },

    header: {
        display: "flex",
        alignItems: "center",
        justifyContent: "space-between",
        flexWrap: "wrap",
        columnGap: "12px",
        rowGap: "8px"
    },

    title: {
        fontSize: tokens.fontSizeBase400,
        fontWeight: tokens.fontWeightSemibold,
        ...shorthands.margin("0")
    },

    grid: {
        display: "grid",
        gridTemplateColumns:
            "repeat(auto-fit, minmax(min(100%, 180px), 1fr))",
        columnGap: "16px",
        rowGap: "16px",
        ...shorthands.margin("0")
    },

    label: {
        fontSize: tokens.fontSizeBase200,
        color: tokens.colorNeutralForeground2
    },

    value: {
        fontSize: tokens.fontSizeBase300,
        fontWeight: tokens.fontWeightSemibold,
        overflowWrap: "anywhere",
        ...shorthands.margin("4px", "0", "0")
    },

    details: {
        backgroundColor: tokens.colorNeutralBackground2,
        ...shorthands.padding("12px"),
        ...shorthands.borderRadius("6px")
    },

    list: {
        paddingLeft: "20px"
    }
});

function formatProgress(
    value: Date | null
): string {

    if (!value || !Number.isFinite(value.getTime())) {
        return "Not available";
    }

    return value.toISOString()
        .slice(0, 19)
        .replace("T", " ") + " UTC";
}

export function DealHealthView(
    props: DealHealthViewProps
): React.ReactElement {

    const styles = useStyles();

    const [, setClockTick] = React.useState(0);

    React.useEffect(() => {
        return props.subscribeClock(() => {
            setClockTick(previous => previous + 1);
        });
    }, [props.subscribeClock]);

    const asOf = new Date();

    const result = evaluateDealHealth(
        props.facts,
        asOf
    );

    const status = statuses[result.status];

    return (
        <section
            className={styles.panel}
            aria-label="Deal Health"
            tabIndex={0}
        >
            <div className={styles.header}>
                <h2 className={styles.title}>
                    Deal Health
                </h2>

                <Badge
                    color={status.color}
                    appearance="tint"
                >
                    {status.label}
                </Badge>
            </div>

            <dl className={styles.grid}>
                <div>
                    <dt className={styles.label}>Stage</dt>
                    <dd className={styles.value}>
                        {props.stage}
                    </dd>
                </div>

                <div>
                    <dt className={styles.label}>
                        Expected close date
                    </dt>
                    <dd className={styles.value}>
                        {props.facts.expectedCloseDate
                            ?? "Not available"}
                    </dd>
                </div>

                <div>
                    <dt className={styles.label}>
                        Last progress
                    </dt>
                    <dd className={styles.value}>
                        {formatProgress(
                            props.facts.lastProgressOn
                        )}
                    </dd>
                </div>

                <div>
                    <dt className={styles.label}>
                        Next follow-up date
                    </dt>
                    <dd className={styles.value}>
                        {props.facts.nextFollowupDate
                            ?? "Not available"}
                    </dd>
                </div>

                <div>
                    <dt className={styles.label}>
                        Next step
                    </dt>
                    <dd className={styles.value}>
                        {props.nextStep}
                    </dd>
                </div>
            </dl>

            <div
                className={styles.details}
                role="status"
                aria-live="polite"
                aria-atomic="true"
            >
                <strong>{status.description}</strong>

                {result.reasons.length > 0 && (
                    <ul className={styles.list}>
                        {result.reasons.map(reason => (
                            <li key={reason}>
                                {riskLabels[reason]}
                            </li>
                        ))}
                    </ul>
                )}

                {result.unavailableFacts.length > 0 && (
                    <div>
                        <p>Missing or invalid data:</p>

                        <ul className={styles.list}>
                            {result.unavailableFacts.map(fact => (
                                <li key={fact}>
                                    {factLabels[fact]}
                                </li>
                            ))}
                        </ul>
                    </div>
                )}
            </div>

            <span className={styles.label}>
                Evaluated at: {formatProgress(asOf)}
            </span>
        </section>
    );
}