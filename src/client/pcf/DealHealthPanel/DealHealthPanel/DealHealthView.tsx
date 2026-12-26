
import * as React from "react";
import {
    Badge,
    makeStyles,
    mergeClasses,
    shorthands,
    tokens
} from "@fluentui/react-components";
import { evaluateDealHealth } from "./dealHealth";
import type { PanelInputs } from "./pcfInput";
import type { RiskReason, UnavailableFact } from "./types";

interface DealHealthViewProps extends PanelInputs {
    subscribeClock: (listener: () => void) => (() => void);
}

const statuses = {
    healthy: {
        label: "Healthy",
        color: "success",
        symbol: "✓",
        description: "No active risk indicators."
    },
    "at-risk": {
        label: "At Risk",
        color: "warning",
        symbol: "!",
        description: "This deal needs attention."
    },
    closed: {
        label: "Closed",
        color: "informative",
        symbol: "–",
        description: "Closed opportunity. No active risk."
    },
    unavailable: {
        label: "Data unavailable",
        color: "important",
        symbol: "?",
        description: "Health cannot be fully evaluated."
    }
} as const;

const riskLabels: Record<RiskReason, string> = {
    "overdue-close": "Expected close date has passed.",
    "stale-progress": "No progress for more than 14 days.",
    "overdue-followup": "Next follow-up date has passed."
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
        rowGap: "18px",
        width: "100%",
        minWidth: 0,
        boxSizing: "border-box",
        textAlign: "left",
        fontFamily: tokens.fontFamilyBase,
        color: tokens.colorNeutralForeground1,
        backgroundColor: tokens.colorNeutralBackground1,

        ...shorthands.padding("20px"),
        ...shorthands.border("1px", "solid", tokens.colorNeutralStroke2),
        ...shorthands.borderRadius("12px"),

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

    headingGroup: {
        display: "flex",
        alignItems: "center",
        columnGap: "10px",
        minWidth: 0
    },

    headingIcon: {
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        width: "36px",
        height: "36px",
        flexShrink: 0,
        color: tokens.colorBrandForeground1,
        backgroundColor: tokens.colorBrandBackground2,
        ...shorthands.borderRadius("10px")
    },

    title: {
        fontSize: tokens.fontSizeBase500,
        lineHeight: tokens.lineHeightBase500,
        fontWeight: tokens.fontWeightSemibold,
        ...shorthands.margin("0")
    },

    statusBadge: {
        flexShrink: 0
    },

    summary: {
        display: "flex",
        alignItems: "flex-start",
        columnGap: "12px",
        ...shorthands.padding("14px"),
        ...shorthands.border("1px", "solid", tokens.colorNeutralStroke2),
        ...shorthands.borderRadius("10px")
    },

    healthy: {
        backgroundColor: tokens.colorPaletteGreenBackground1,
        ...shorthands.borderColor(tokens.colorPaletteGreenBorder1)
    },

    atRisk: {
        backgroundColor: tokens.colorPaletteDarkOrangeBackground1,
        ...shorthands.borderColor(tokens.colorPaletteDarkOrangeBorder1)
    },

    closed: {
        backgroundColor: tokens.colorNeutralBackground3,
        ...shorthands.borderColor(tokens.colorNeutralStroke2)
    },

    unavailable: {
        backgroundColor: tokens.colorNeutralBackground2,
        ...shorthands.borderColor(tokens.colorNeutralStroke1)
    },

    statusIcon: {
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        width: "26px",
        height: "26px",
        flexShrink: 0,
        fontSize: tokens.fontSizeBase400,
        fontWeight: tokens.fontWeightBold,
        backgroundColor: tokens.colorNeutralBackground1,
        ...shorthands.border("1px", "solid", "currentColor"),
        ...shorthands.borderRadius("50%")
    },

    healthyIcon: {
        color: tokens.colorPaletteGreenForeground1
    },

    riskIcon: {
        color: tokens.colorPaletteDarkOrangeForeground1
    },

    neutralIcon: {
        color: tokens.colorNeutralForeground2
    },

    summaryContent: {
        flexGrow: 1,
        minWidth: 0
    },

    statusTitle: {
        display: "block",
        lineHeight: tokens.lineHeightBase400,
        fontSize: tokens.fontSizeBase400,
        fontWeight: tokens.fontWeightSemibold
    },

    list: {
        display: "flex",
        flexDirection: "column",
        rowGap: "5px",
        fontSize: tokens.fontSizeBase300,
        lineHeight: tokens.lineHeightBase300,
        ...shorthands.margin("8px", "0", "0"),
        ...shorthands.padding("0", "0", "0", "20px")
    },

    missingLabel: {
        fontSize: tokens.fontSizeBase300,
        fontWeight: tokens.fontWeightSemibold,
        ...shorthands.margin("12px", "0", "0")
    },

    grid: {
        display: "grid",
        gridTemplateColumns:
            "repeat(auto-fit, minmax(min(100%, 168px), 1fr))",
        ...shorthands.gap("10px"),
        ...shorthands.margin("0")
    },

    fact: {
        display: "flex",
        flexDirection: "column",
        alignItems: "flex-start",
        minWidth: 0,
        backgroundColor: tokens.colorNeutralBackground2,
        ...shorthands.padding("12px"),
        ...shorthands.border("1px", "solid", tokens.colorNeutralStroke2),
        ...shorthands.borderRadius("8px")
    },

    label: {
        fontSize: tokens.fontSizeBase200,
        lineHeight: tokens.lineHeightBase200,
        color: tokens.colorNeutralForeground2
    },

    value: {
        fontSize: tokens.fontSizeBase400,
        lineHeight: tokens.lineHeightBase400,
        fontWeight: tokens.fontWeightSemibold,
        overflowWrap: "anywhere",
        ...shorthands.margin("7px", "0", "0")
    },

    progressValue: {
        fontSize: tokens.fontSizeBase300,
        lineHeight: tokens.lineHeightBase300
    },

    nextStep: {
        display: "flex",
        alignItems: "flex-start",
        columnGap: "12px",
        ...shorthands.padding("12px", "14px"),
        ...shorthands.border("1px", "solid", tokens.colorNeutralStroke2),
        ...shorthands.borderRadius("8px"),
        ...shorthands.margin("0")
    },

    nextStepIcon: {
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
        width: "32px",
        height: "32px",
        flexShrink: 0,
        color: tokens.colorBrandForeground1,
        backgroundColor: tokens.colorBrandBackground2,
        ...shorthands.borderRadius("8px")
    },

    nextStepContent: {
        minWidth: 0,
        flexGrow: 1,
        ...shorthands.margin("0")
    },

    footer: {
        display: "flex",
        justifyContent: "space-between",
        alignItems: "center",
        flexWrap: "wrap",
        columnGap: "8px",
        rowGap: "4px",
        paddingTop: "10px",
        ...shorthands.borderTop(
            "1px",
            "solid",
            tokens.colorNeutralStroke2
        )
    }
});

function formatProgress(value: Date | null): string {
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

    const result = evaluateDealHealth(props.facts, asOf);

    const status = statuses[result.status];

    const summaryStyle = {
        healthy: styles.healthy,
        "at-risk": styles.atRisk,
        closed: styles.closed,
        unavailable: styles.unavailable
    }[result.status];

    const iconStyle =
        result.status === "healthy"
            ? styles.healthyIcon
            : result.status === "at-risk"
                ? styles.riskIcon
                : styles.neutralIcon;

    return (
        <section
            className={styles.panel}
            aria-label="Deal Health"
            tabIndex={0}
        >
            <header className={styles.header}>
                <div className={styles.headingGroup}>
                    <span
                        className={styles.headingIcon}
                        aria-hidden="true"
                    >
                        <svg
                            width="20"
                            height="20"
                            viewBox="0 0 24 24"
                            fill="none"
                            stroke="currentColor"
                            strokeWidth="1.8"
                            strokeLinecap="round"
                            strokeLinejoin="round"
                        >
                            <path d="M3 12h4l3-7 4 14 3-7h4" />
                        </svg>
                    </span>

                    <h2 className={styles.title}>
                        Deal Health
                    </h2>
                </div>

                <Badge
                    className={styles.statusBadge}
                    color={status.color}
                    appearance="tint"
                    size="large"
                >
                    {status.label}
                </Badge>
            </header>

            <div
                className={mergeClasses(
                    styles.summary,
                    summaryStyle
                )}
                role="status"
                aria-live="polite"
                aria-atomic="true"
            >
                <span
                    className={mergeClasses(
                        styles.statusIcon,
                        iconStyle
                    )}
                    aria-hidden="true"
                >
                    {status.symbol}
                </span>

                <div className={styles.summaryContent}>
                    <strong className={styles.statusTitle}>
                        {status.description}
                    </strong>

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
                        <>
                            <p className={styles.missingLabel}>
                                Missing or invalid data:
                            </p>

                            <ul className={styles.list}>
                                {result.unavailableFacts.map(fact => (
                                    <li key={fact}>
                                        {factLabels[fact]}
                                    </li>
                                ))}
                            </ul>
                        </>
                    )}
                </div>
            </div>

            <dl className={styles.grid}>
                <div className={styles.fact}>
                    <dt className={styles.label}>
                        Sales stage
                    </dt>

                    <dd className={styles.value}>
                        {props.stage}
                    </dd>
                </div>

                <div className={styles.fact}>
                    <dt className={styles.label}>
                        Expected close date
                    </dt>

                    <dd className={styles.value}>
                        {props.facts.expectedCloseDate
                            ?? "Not available"}
                    </dd>
                </div>

                <div className={styles.fact}>
                    <dt className={styles.label}>
                        Last progress
                    </dt>

                    <dd className={mergeClasses(
                        styles.value,
                        styles.progressValue
                    )}>
                        {formatProgress(
                            props.facts.lastProgressOn
                        )}
                    </dd>
                </div>

                <div className={styles.fact}>
                    <dt className={styles.label}>
                        Next follow-up date
                    </dt>

                    <dd className={styles.value}>
                        {props.facts.nextFollowupDate
                            ?? "Not available"}
                    </dd>
                </div>
            </dl>

            <div className={styles.nextStep}>
                <div
                    className={styles.nextStepIcon}
                    aria-hidden="true"
                >
                    <svg
                        width="18"
                        height="18"
                        viewBox="0 0 24 24"
                        fill="none"
                        stroke="currentColor"
                        strokeWidth="1.8"
                        strokeLinecap="round"
                        strokeLinejoin="round"
                    >
                        <path d="M5 12h14m-6-6 6 6-6 6" />
                    </svg>
                </div>

                <dl className={styles.nextStepContent}>
                    <dt className={styles.label}>
                        Next step
                    </dt>

                    <dd className={styles.value}>
                        {props.nextStep}
                    </dd>
                </dl>
            </div>

            <footer className={styles.footer}>
                <span className={styles.label}>
                    Evaluated at: {formatProgress(asOf)}
                </span>
            </footer>
        </section>
    );
}
